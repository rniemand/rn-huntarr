using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace RnHuntarr.Data;

/// <summary>ARCH-08: the single SQLite database. Schema changes go through EF Core migrations (Data/Migrations).</summary>
public sealed class HuntarrDb(DbContextOptions<HuntarrDb> options) : DbContext(options)
{
    public DbSet<GeneralSettings> GeneralSettings => Set<GeneralSettings>();
    public DbSet<SwaparrSettings> SwaparrSettings => Set<SwaparrSettings>();
    public DbSet<AppDefaults> AppDefaults => Set<AppDefaults>();
    public DbSet<Instance> Instances => Set<Instance>();
    public DbSet<SearchedEntity> SearchedEntities => Set<SearchedEntity>();
    public DbSet<HourlyCap> HourlyCaps => Set<HourlyCap>();
    public DbSet<HistoryEntry> History => Set<HistoryEntry>();
    public DbSet<InstanceStats> Stats => Set<InstanceStats>();
    public DbSet<User> Users => Set<User>();
    public DbSet<SwaparrStrike> SwaparrStrikes => Set<SwaparrStrike>();
    public DbSet<SwaparrRemoved> SwaparrRemoved => Set<SwaparrRemoved>();
    public DbSet<Schedule> Schedules => Set<Schedule>();
    public DbSet<ScheduleRun> ScheduleRuns => Set<ScheduleRun>();
    public DbSet<SabnzbdInstance> SabnzbdInstances => Set<SabnzbdInstance>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<GeneralSettings>().ToTable("general_settings").Property(s => s.Id).ValueGeneratedNever();
        b.Entity<SwaparrSettings>().ToTable("swaparr_settings").Property(s => s.Id).ValueGeneratedNever();
        b.Entity<AppDefaults>().ToTable("app_defaults").HasKey(d => d.App);
        b.Entity<Instance>().ToTable("instances");
        b.Entity<SearchedEntity>().ToTable("searched_entities").HasKey(s => new { s.InstanceId, s.EntityType, s.EntityKey });
        b.Entity<HourlyCap>().ToTable("hourly_caps").HasKey(c => new { c.InstanceId, c.HourStart });
        b.Entity<HistoryEntry>().ToTable("history");
        b.Entity<HistoryEntry>().HasIndex(h => h.Timestamp); // HIST-02 ordering, HIST-05 prune
        b.Entity<HistoryEntry>().HasIndex(h => h.InstanceId);
        b.Entity<InstanceStats>().ToTable("stats").HasKey(s => s.InstanceId);
        b.Entity<SwaparrStrike>().ToTable("swaparr_strikes").HasKey(s => new { s.InstanceId, s.QueueId });
        b.Entity<SwaparrRemoved>().ToTable("swaparr_removed").HasKey(r => new { r.InstanceId, r.Hash });
        b.Entity<Schedule>().ToTable("schedules");
        b.Entity<ScheduleRun>().ToTable("schedule_runs");
        b.Entity<SabnzbdInstance>().ToTable("sabnzbd_instances");
        b.Entity<User>().ToTable("user").Property(u => u.Id).ValueGeneratedNever();

        foreach (var entity in b.Model.GetEntityTypes())
        {
            foreach (var p in entity.GetProperties())
            {
                p.SetColumnName(JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name));
                if (p.ClrType == typeof(DateTime))
                    p.SetValueConverter(new Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTime, DateTime>(
                        v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc)));
                if (p.ClrType == typeof(ArrApp))
                    p.SetValueConverter(new Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<ArrApp, string>(
                        v => v.ToString().ToLowerInvariant(), v => Enum.Parse<ArrApp>(v, true)));
            }
        }
    }

    /// <summary>Applies pending migrations and seeds any missing settings rows with built-in defaults (CFG-02).</summary>
    public void Initialize()
    {
        Database.Migrate();
        if (!GeneralSettings.Any()) GeneralSettings.Add(new());
        if (!SwaparrSettings.Any()) SwaparrSettings.Add(new());
        var existing = AppDefaults.Select(d => d.App).ToHashSet();
        AppDefaults.AddRange(Enum.GetValues<ArrApp>().Where(a => !existing.Contains(a)).Select(Data.AppDefaults.BuiltIn));
        SaveChanges();
    }
}
