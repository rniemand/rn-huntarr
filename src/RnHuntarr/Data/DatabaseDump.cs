using System.Data;
using System.Data.Common;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;

namespace RnHuntarr.Data;

/// <summary>
/// OPS-17: the data in a backup's zip (docs/MARIADB-ONLY.md §4.3): <c>data/{table}.jsonl</c> for each table, with the names of its columns
/// and then an array for each row, and <c>manifest.json</c>. The tables are those of the migration the database was at.
/// </summary>
public static class DatabaseDump
{
    private const int Format = 1, RowsAtOnce = 500, CharsAtOnce = 1_000_000; // well under MariaDB's max_allowed_packet
    private const string ManifestName = "manifest.json", History = "__EFMigrationsHistory";
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(30); // a big table takes longer than a query may

    public sealed record Manifest(int Format, string Version, string Migration, Dictionary<string, long> Tables);

    /// <summary>Every row as of one moment, while the app goes on writing.</summary>
    public static void Write(HuntarrDb db, ZipArchive zip)
    {
        var applied = db.Database.GetAppliedMigrations().LastOrDefault();
        if (applied is null || Tables(db, applied) is not { } tables) throw new InvalidOperationException("The MariaDB database isn't one that this version knows.");
        using var moment = db.Database.BeginTransaction(IsolationLevel.RepeatableRead); // from the first read on
        var counts = new Dictionary<string, long>();
        foreach (var (table, columns) in tables)
        {
            using var read = Command(moment, $"SELECT {Names(columns)} FROM `{table}`");
            using var rows = read.ExecuteReader();
            using var file = new BufferedStream(zip.CreateEntry(FileOf(table)).Open(), 1 << 16);
            using var json = new Utf8JsonWriter(file, new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }); // goes to no web page
            json.WriteStartArray();
            foreach (var c in columns) json.WriteStringValue(c);
            End();
            var count = 0L;
            for (; rows.Read(); count++)
            {
                json.WriteStartArray();
                for (var i = 0; i < columns.Count; i++) Value(json, rows.GetValue(i), $"{table}.{columns[i]}");
                End();
            }
            counts[table] = count;

            void End()
            {
                json.WriteEndArray();
                json.Flush();
                json.Reset();
                file.WriteByte((byte)'\n');
            }
        }
        using var last = zip.CreateEntry(ManifestName).Open();
        JsonSerializer.Serialize(last, new Manifest(Format, SystemEndpoints.Version.Split('+')[0], applied, counts), JsonSerializerOptions.Web);
    }

    private static void Value(Utf8JsonWriter json, object value, string column)
    {
        switch (value)
        {
            case DBNull: json.WriteNullValue(); break;
            case bool v: json.WriteBooleanValue(v); break;
            case int v: json.WriteNumberValue(v); break;
            case long v: json.WriteNumberValue(v); break;
            case double v: json.WriteNumberValue(v); break;
            case string v: json.WriteStringValue(v); break;
            case Guid v: json.WriteStringValue(v); break;
            case DateTime v: json.WriteStringValue(v.ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture)); break;
            case TimeSpan v: json.WriteStringValue(v.ToString("c")); break;
            default: throw new InvalidOperationException($"{column} holds a {value.GetType().Name}, which a backup has no form for.");
        }
    }

    /// <summary>What is wrong with a backup, in words for the user; null: nothing. Reads all of it, and needs no server.</summary>
    public static string? Check(ZipArchive zip, HuntarrDb db)
    {
        try
        {
            if (ReadManifest(zip) is not { } manifest) return "This isn't an RnHuntarr backup.";
            if (manifest.Format != Format || Tables(db, manifest.Migration) is not { } tables) return "This backup is from a newer version of RnHuntarr. Update RnHuntarr first.";
            if (zip.Entries.FirstOrDefault(e => !Intact(e)) is { } damaged) return Damaged($"{damaged.FullName} isn't what was saved");
            var files = zip.Entries.Select(e => e.FullName).Where(n => n.StartsWith("data/", StringComparison.Ordinal)).Order(StringComparer.Ordinal);
            if (!files.SequenceEqual(tables.Keys.Select(FileOf).Order(StringComparer.Ordinal)) || !manifest.Tables.Keys.ToHashSet().SetEquals(tables.Keys))
                return Damaged("it doesn't have the tables of its version");
            foreach (var (table, columns) in tables)
            {
                using var lines = Lines(zip, table);
                var names = Columns(lines);
                if (names.Count != columns.Count || !names.ToHashSet().SetEquals(columns)) return Damaged($"{table} doesn't have the columns of its version");
                var count = 0L;
                for (; lines.ReadLine() is { } line; count++)
                {
                    using var row = JsonDocument.Parse(line);
                    if (row.RootElement.ValueKind != JsonValueKind.Array || row.RootElement.GetArrayLength() != columns.Count
                        || row.RootElement.EnumerateArray().Any(v => v.ValueKind is JsonValueKind.Array or JsonValueKind.Object)) return Damaged($"row {count + 1} of {table} can't be read");
                }
                if (count != manifest.Tables[table]) return Damaged($"{table} has {count} rows and not {manifest.Tables[table]}");
            }
            return null;
        }
        catch (Exception e) when (e is InvalidDataException or JsonException or DecoderFallbackException or EndOfStreamException)
        {
            return Damaged(e.Message.TrimEnd('.'));
        }

        static string Damaged(string how) => $"This backup is damaged: {how}.";
    }

    /// <summary>
    /// OPS-14: makes the database what the backup holds, in the tables of this version. What was in RnHuntarr's tables is gone, also when this
    /// throws, as MariaDB can't take back dropping a table; it can be called again then. Tables that aren't RnHuntarr's stay.
    /// </summary>
    public static void Load(ZipArchive zip, HuntarrDb db)
    {
        if (Check(zip, db) is { } problem) throw new InvalidDataException(problem); // so that its names are safe to put in SQL
        var manifest = ReadManifest(zip)!;
        var before = db.Database.GetCommandTimeout();
        db.Database.SetCommandTimeout(Limit);
        try
        {
            // of any version: a load that was cut short may have left some
            var all = db.Database.GetMigrations().SelectMany(m => Tables(db, m)!.Keys).Append(History).Distinct();
#pragma warning disable EF1002 // the names are RnHuntarr's own
            db.Database.ExecuteSqlRaw($"DROP TABLE IF EXISTS {Names(all)}");
#pragma warning restore EF1002
            db.Database.Migrate(manifest.Migration);
            using (var transaction = db.Database.BeginTransaction())
            {
                foreach (var (table, count) in manifest.Tables) Fill(zip, transaction, table, count);
                transaction.Commit();
            }
            db.Database.Migrate();
        }
        finally { db.Database.SetCommandTimeout(before); }
    }

    private static void Fill(ZipArchive zip, IDbContextTransaction transaction, string table, long count)
    {
        using (var empty = Command(transaction, $"DELETE FROM `{table}`")) empty.ExecuteNonQuery(); // a migration may have put rows in
        using var lines = Lines(zip, table);
        var insert = $"INSERT INTO `{table}` ({Names(Columns(lines))}) VALUES ";
        var (rows, chars) = (new List<string>(), 0);
        while (lines.ReadLine() is { } line)
        {
            if (rows.Count == RowsAtOnce || rows.Count > 0 && chars + line.Length > CharsAtOnce) Insert();
            rows.Add(line);
            chars += line.Length;
        }
        if (rows.Count > 0) Insert();
        using var counted = Command(transaction, $"SELECT COUNT(*) FROM `{table}`");
        if (Convert.ToInt64(counted.ExecuteScalar()) is var there && there != count) throw new InvalidOperationException($"{count} rows were read for {table}, but {there} are in MariaDB.");

        void Insert()
        {
            using var command = Command(transaction, "");
            var sql = new StringBuilder(insert);
            foreach (var line in rows)
            {
                using var row = JsonDocument.Parse(line);
                sql.Append(sql.Length == insert.Length ? '(' : ",(");
                var first = true;
                foreach (var value in row.RootElement.EnumerateArray())
                {
                    var p = command.CreateParameter();
                    (p.ParameterName, p.Value) = ($"@p{command.Parameters.Count}", value.ValueKind switch
                    {
                        JsonValueKind.Null => DBNull.Value,
                        JsonValueKind.True => true,
                        JsonValueKind.False => false,
                        JsonValueKind.Number => value.TryGetInt64(out var whole) ? whole : value.GetDouble(),
                        _ => value.GetString(),
                    });
                    command.Parameters.Add(p);
                    sql.Append(first ? "" : ",").Append(p.ParameterName);
                    first = false;
                }
                sql.Append(')');
            }
            command.CommandText = sql.ToString();
            command.ExecuteNonQuery();
            rows.Clear();
            chars = 0;
        }
    }

    /// <summary>The tables with their columns as a migration left them; null: this version doesn't have that migration.</summary>
    private static SortedDictionary<string, List<string>>? Tables(HuntarrDb db, string migration)
    {
        var migrations = db.GetService<IMigrationsAssembly>();
        return !migrations.Migrations.TryGetValue(migration, out var type) ? null
            : new(migrations.CreateMigration(type, db.Database.ProviderName!).TargetModel.GetEntityTypes()
                .ToDictionary(t => t.GetTableName()!, t => t.GetProperties().Select(p => p.GetColumnName()).ToList()), StringComparer.Ordinal);
    }

    private static Manifest? ReadManifest(ZipArchive zip)
    {
        if (zip.GetEntry(ManifestName) is not { } entry) return null;
        using var file = entry.Open();
        return JsonSerializer.Deserialize<Manifest>(file, JsonSerializerOptions.Web) is { Migration: not null, Tables: not null } manifest ? manifest : null;
    }

    private static StreamReader Lines(ZipArchive zip, string table) => new(zip.GetEntry(FileOf(table))!.Open(), new UTF8Encoding(false, throwOnInvalidBytes: true));
    private static List<string> Columns(StreamReader lines) => JsonSerializer.Deserialize<List<string>>(lines.ReadLine() ?? "[]") ?? [];
    private static string FileOf(string table) => $"data/{table}.jsonl";
    private static string Names(IEnumerable<string> names) => string.Join(", ", names.Select(n => $"`{n}`"));

    private static DbCommand Command(IDbContextTransaction transaction, string sql)
    {
        var t = transaction.GetDbTransaction();
        var command = t.Connection!.CreateCommand();
        (command.Transaction, command.CommandTimeout, command.CommandText) = (t, (int)Limit.TotalSeconds, sql);
        return command;
    }

    /// <summary>shortcut: .NET 10 doesn't compare a zip's checksums when it reads one; .NET 11 does, and then this can go.</summary>
    private static bool Intact(ZipArchiveEntry entry)
    {
        using var file = entry.Open();
        var (crc, buffer) = (uint.MaxValue, new byte[1 << 16]);
        while (file.Read(buffer) is > 0 and var read)
            foreach (var b in buffer.AsSpan(0, read)) crc = Crc[(byte)(crc ^ b)] ^ crc >> 8;
        return ~crc == entry.Crc32;
    }

    private static readonly uint[] Crc = [.. Enumerable.Range(0, 256).Select(i =>
    {
        var c = (uint)i;
        for (var bit = 0; bit < 8; bit++) c = (c & 1) == 0 ? c >> 1 : c >> 1 ^ 0xEDB88320;
        return c;
    })];
}
