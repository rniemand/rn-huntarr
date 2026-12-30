using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;

namespace RnHuntarr.Data;

/// <summary>A database setting that can't work; startup stops with <see cref="Exception.Message"/>, which never holds a password.</summary>
public sealed class DatabaseConfigException(string message) : Exception(message);

/// <summary>DB-02: where RnHuntarr keeps its state: the MariaDB database named by DB_CONNECTION_STRING. See docs/MARIADB-ONLY.md.</summary>
public sealed class DatabaseConfig
{
    /// <summary>DB-17: the last version that reads rn-huntarr.db, and copies it into MariaDB.</summary>
    public const string LastSqliteVersion = "0.2.345";

    private readonly MySqlConnectionStringBuilder _maria;
    private readonly string _configDir;

    private DatabaseConfig(MySqlConnectionStringBuilder maria, string configDir) => (_maria, _configDir) = (maria, configDir);

    /// <summary>DB-02, DB-16: reads DB_CONNECTION_STRING; throws <see cref="DatabaseConfigException"/> saying what to set.</summary>
    public static DatabaseConfig From(IConfiguration config, string configDir)
    {
        var moving = HasSqliteFile(configDir) ? " " + MoveOver(configDir) : "";
        if (config["DB_ENGINE"]?.Trim().Equals("sqlite", StringComparison.OrdinalIgnoreCase) == true)
            throw new DatabaseConfigException($"SQLite is no longer supported: remove DB_ENGINE, and name a MariaDB database in DB_CONNECTION_STRING.{moving}");
        if (string.IsNullOrWhiteSpace(config["DB_CONNECTION_STRING"]))
            throw new DatabaseConfigException($"RnHuntarr needs a MariaDB database: set DB_CONNECTION_STRING, e.g. Server=mariadb;Database=rnhuntarr;User=rnhuntarr;Password=….{moving}");
        MySqlConnectionStringBuilder maria;
        try
        {
            maria = new MySqlConnectionStringBuilder(config["DB_CONNECTION_STRING"]);
        }
        catch (ArgumentException e)
        {
            throw new DatabaseConfigException($"DB_CONNECTION_STRING isn't a valid connection string: {Logging.Redact(e.Message)}");
        }
        if (string.IsNullOrWhiteSpace(maria.Server))
            throw new DatabaseConfigException("DB_CONNECTION_STRING has no Server=: name the MariaDB host.");
        if (string.IsNullOrWhiteSpace(maria.Database))
            throw new DatabaseConfigException("DB_CONNECTION_STRING has no Database=: name the database RnHuntarr should use (it is created if it doesn't exist and the user may).");
        return new(maria, configDir);
    }

    private static bool HasSqliteFile(string configDir) => File.Exists(Path.Combine(configDir, "rn-huntarr.db"));

    /// <summary>DB-17: how the data of an older version gets here. <paramref name="empty"/>: the database that was found empty.</summary>
    private static string MoveOver(string configDir, string? empty = null) =>
        $"rn-huntarr.db in {configDir} holds data of an RnHuntarr that used SQLite. This version only uses MariaDB{(empty is null ? "" : $", and the database {empty} is empty")}. "
        + $"To move your data over, start version {LastSqliteVersion} once with DB_ENGINE=mariadb and the same DB_CONNECTION_STRING: it copies everything. "
        + "Then start this version again. To start empty instead, move rn-huntarr.db out of that folder.";

    /// <summary>For logs and errors: never the password (DB-11).</summary>
    public string Describe() => $"MariaDB database {_maria.Database} at {_maria.Server}:{_maria.Port} as {_maria.UserID}";

    /// <summary>A context of its own, for a backup.</summary>
    public HuntarrDb Open() => new HuntarrDb(new DbContextOptionsBuilder<HuntarrDb>().UseMariaDb(_maria.ConnectionString).Options);

    public void Register(IServiceCollection services) =>
        services.AddSingleton(this).AddDbContext<HuntarrDb>(o => o.UseMariaDb(_maria.ConnectionString));

    /// <summary>
    /// Brings the database to the current schema (DB-04), after waiting for the server (DB-03) and creating the database if it's missing.
    /// Stops when it is empty while an older version's data is in CONFIG_DIR (DB-17). Seeding is left to the caller.
    /// </summary>
    /// <param name="applyRestore">OPS-14: before anything looks at the tables, as a restore that was cut short leaves only some.</param>
    /// <param name="beforeUpdate">OPS-15: when the tables of an existing install are about to change.</param>
    public void Migrate(HuntarrDb db, ILogger log, Action? applyRestore = null, Action? beforeUpdate = null)
    {
        WaitForServer(_maria, TimeSpan.FromSeconds(60), log);
        EnsureDatabase(_maria);
        applyRestore?.Invoke();
        var existing = db.Database.GetAppliedMigrations().Any();
        // Seed always adds that row; without it, a copy by the last SQLite version failed after it made the tables.
        if (HasSqliteFile(_configDir) && !(existing && db.GeneralSettings.Any())) throw new DatabaseConfigException(MoveOver(_configDir, _maria.Database));
        // Migrate() takes a lock in the database and compares the whole model even when there is nothing to do; the tests do the comparing.
        if (db.Database.GetPendingMigrations().Any())
        {
            if (existing) beforeUpdate?.Invoke();
            db.Database.Migrate();
        }
        log.LogInformation("Using {Database}", Describe());
        if (HasSqliteFile(_configDir)) // DB-17: its data may be the newer, when MariaDB was only tried before
            log.LogWarning("rn-huntarr.db in {ConfigDir} is not used: the MariaDB database {Database} already holds RnHuntarr's data. If that is all there, you can delete the file", _configDir, _maria.Database);
    }

    /// <summary>DB-03: the server may start alongside RnHuntarr (one compose file). Wrong credentials fail at once.</summary>
    public static void WaitForServer(MySqlConnectionStringBuilder m, TimeSpan timeout, ILogger log)
    {
        var server = new MySqlConnectionStringBuilder(m.ConnectionString) { Database = "", ConnectionTimeout = 5 };
        var until = DateTime.UtcNow + timeout;
        for (var logged = false; ; logged = true)
        {
            try
            {
                using var c = new MySqlConnection(server.ConnectionString);
                c.Open();
                return;
            }
            catch (MySqlException e) when (e.Number is 1044 or 1045)
            {
                throw new DatabaseConfigException($"MariaDB at {m.Server}:{m.Port} refused user {m.UserID}: {Logging.Redact(e.Message)} Check User= and Password= in DB_CONNECTION_STRING.");
            }
            catch (MySqlException e)
            {
                if (DateTime.UtcNow >= until)
                    throw new DatabaseConfigException($"Can't reach MariaDB at {m.Server}:{m.Port} after {timeout.TotalSeconds:0} s: {Logging.Redact(e.Message)}");
                if (!logged) log.LogInformation("Waiting for MariaDB at {Server}:{Port}…", m.Server, m.Port);
                Thread.Sleep(TimeSpan.FromSeconds(2));
            }
        }
    }

    /// <summary>DB-04: creates the database (utf8mb4, binary collation) when it's missing; says how when the user may not.</summary>
    private static void EnsureDatabase(MySqlConnectionStringBuilder m)
    {
        using var c = new MySqlConnection(new MySqlConnectionStringBuilder(m.ConnectionString) { Database = "" }.ConnectionString);
        c.Open();
        using var exists = new MySqlCommand("SELECT COUNT(*) FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = @db", c);
        exists.Parameters.AddWithValue("@db", m.Database);
        if (Convert.ToInt64(exists.ExecuteScalar()) > 0) return;
        var name = $"`{m.Database.Replace("`", "``")}`";
        var create = $"CREATE DATABASE {name} CHARACTER SET utf8mb4 COLLATE {HuntarrDb.Collation}";
        try
        {
            using var cmd = new MySqlCommand(create, c);
            cmd.ExecuteNonQuery();
        }
        catch (MySqlException e) when (e.Number is 1044 or 1045 or 1227)
        {
            throw new DatabaseConfigException($"The database {m.Database} doesn't exist and user {m.UserID} may not create it. "
                + $"As a MariaDB admin, run: {create}; GRANT ALL ON {name}.* TO '{m.UserID}'@'%';");
        }
    }
}
