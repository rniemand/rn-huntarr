using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;

namespace RnHuntarr.Data;

/// <summary>A database setting that can't work; startup stops with <see cref="Exception.Message"/>, which never holds a password.</summary>
public sealed class DatabaseConfigException(string message) : Exception(message);

/// <summary>
/// DB-01/02: where RnHuntarr keeps its state: SQLite in CONFIG_DIR (the default), or the MariaDB database named by
/// DB_CONNECTION_STRING when DB_ENGINE is <c>mariadb</c> (or <c>mysql</c>). See docs/DATABASE.md.
/// </summary>
public sealed class DatabaseConfig
{
    public const string Sqlite = "sqlite", MariaDb = "mariadb";

    /// <summary><see cref="Sqlite"/> or <see cref="MariaDb"/>; <c>database</c> in /api/system/info (DB-12).</summary>
    public string Engine { get; }
    public string SqlitePath { get; }
    private readonly MySqlConnectionStringBuilder? _maria;

    private DatabaseConfig(string engine, string sqlitePath, MySqlConnectionStringBuilder? maria) =>
        (Engine, SqlitePath, _maria) = (engine, sqlitePath, maria);

    /// <summary>DB-02: reads DB_ENGINE and DB_CONNECTION_STRING; throws <see cref="DatabaseConfigException"/> saying what to set.</summary>
    public static DatabaseConfig From(IConfiguration config, string configDir)
    {
        var sqlitePath = Path.Combine(configDir, "rn-huntarr.db");
        var engine = config["DB_ENGINE"]?.Trim().ToLowerInvariant();
        if (engine is null or "" or Sqlite) return new(Sqlite, sqlitePath, null);
        if (engine is not (MariaDb or "mysql"))
            throw new DatabaseConfigException($"DB_ENGINE={config["DB_ENGINE"]} isn't supported: use sqlite (the default) or mariadb.");
        if (string.IsNullOrWhiteSpace(config["DB_CONNECTION_STRING"]))
            throw new DatabaseConfigException("DB_ENGINE=mariadb needs DB_CONNECTION_STRING, e.g. Server=mariadb;Database=rnhuntarr;User=rnhuntarr;Password=….");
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
        return new(MariaDb, sqlitePath, maria);
    }

    public bool IsMariaDb => Engine == MariaDb;

    /// <summary>For logs and errors: never the password (DB-11).</summary>
    public string Describe() => _maria is { } m ? $"MariaDB database {m.Database} at {m.Server}:{m.Port} as {m.UserID}" : $"SQLite at {SqlitePath}";

    /// <summary>A context of its own on MariaDB, for a backup (OPS-13).</summary>
    public HuntarrDb OpenMariaDb() => new MariaDbHuntarrDb(new DbContextOptionsBuilder<MariaDbHuntarrDb>().UseMariaDb(_maria!.ConnectionString).Options);

    public void Register(IServiceCollection services)
    {
        services.AddSingleton(this);
        if (_maria is { } m) services.AddDbContext<HuntarrDb, MariaDbHuntarrDb>(o => o.UseMariaDb(m.ConnectionString));
        else services.AddDbContext<HuntarrDb>(o => o.UseSqlite($"Data Source={SqlitePath}"));
    }

    /// <summary>
    /// Brings the database to the current schema (DB-04): for MariaDB, after waiting for the server (DB-03) and creating
    /// the database if it's missing, then copying rn-huntarr.db into it while it is empty (DB-07). Seeding is left to the
    /// caller: seeded rows would make the database look in use.
    /// </summary>
    /// <param name="applyRestore">OPS-14: MariaDB only, once the tables are there.</param>
    /// <param name="beforeUpdate">OPS-15: when the tables of an existing install are about to change.</param>
    public void Migrate(HuntarrDb db, ILogger log, Action? applyRestore = null, Action? beforeUpdate = null)
    {
        if (_maria is { } m)
        {
            WaitForServer(m, TimeSpan.FromSeconds(60), log);
            EnsureDatabase(m);
        }
        // Migrate() takes a lock in the database and compares the whole model even when there is nothing to do; the tests do the comparing.
        if (db.Database.GetPendingMigrations().Any())
        {
            if (db.Database.GetAppliedMigrations().Any()) beforeUpdate?.Invoke();
            db.Database.Migrate();
        }
        log.LogInformation("Using {Database}", Describe());
        if (IsMariaDb) applyRestore?.Invoke();
        if (!IsMariaDb || !File.Exists(SqlitePath)) return;
        if (SqliteImport.IsEmpty(db)) SqliteImport.Copy(SqlitePath, db, log);
        else log.LogInformation("MariaDB already holds RnHuntarr's data, so {File} is not used.", SqlitePath); // DB-10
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
        var create = $"CREATE DATABASE {name} CHARACTER SET utf8mb4 COLLATE {MariaDbHuntarrDb.Collation}";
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
