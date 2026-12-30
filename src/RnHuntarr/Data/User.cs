namespace RnHuntarr.Data;

/// <summary>USERS-01: an admin does everything; a user plays media and manages their own account (UserAccess).</summary>
public enum UserRole { User, Admin }

/// <summary>An account (AUTH-02, USERS-01). Username stored in clear, password as bcrypt (SEC-02).</summary>
public sealed class User
{
    /// <summary>USERS-02: the account setup makes, always an admin. Bypass requests count as it.</summary>
    public const int FirstId = 1;

    /// <summary>Generated, and never used again (USERS-03); setup asks for <see cref="FirstId"/>.</summary>
    public int Id { get; set; }
    public string Username { get; set; } = "";
    public string PasswordHash { get; set; } = "";

    /// <summary>Changes whenever existing sessions must end (reset, later password change); sessions carry a copy.</summary>
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");

    public DateTime CreatedAt { get; set; }
    public UserRole Role { get; set; }
    /// <summary>USERS-34: the last request with this account, to within <see cref="Auth.SeenEvery"/>.</summary>
    public DateTime? LastSeenAt { get; set; }

    /// <summary>USERS-18: signed in with a password someone else chose; nothing works until it is changed.</summary>
    public bool MustChangePassword { get; set; }

    /// <summary>USERS-36: the age whose movies and shows a user may see; null: all of them. Nothing for an admin.</summary>
    public int? MaxAge { get; set; }

    /// <summary>USERS-38: how many minutes of video a user may watch in a day, and from when to when none, in the server's time; null: no limit. Nothing for an admin.</summary>
    public int? DailyMinutes { get; set; }
    public TimeOnly? BedStart { get; set; }
    public TimeOnly? BedEnd { get; set; }
    /// <summary>USERS-42: Saturday and Sunday have minutes of their own, and the nights before them a bedtime; false: as every day.</summary>
    public bool OwnWeekend { get; set; }
    public int? WeekendMinutes { get; set; }
    public TimeOnly? WeekendBedStart { get; set; }
    public TimeOnly? WeekendBedEnd { get; set; }

    /// <summary>REQ-14: the quality a request of this account is added in by itself, a profile of the first Radarr and Sonarr; null: an admin answers it.</summary>
    public int? AutoMovieProfile { get; set; }
    public int? AutoShowProfile { get; set; }
    /// <summary>REQ-14: how many movies and shows it can ask for in a calendar month; null: no limit.</summary>
    public int? RequestsPerMonth { get; set; }

    /// <summary>NOTIFY-21: the kinds of messages (<see cref="Notify.PushKinds"/>) it doesn't want on its devices: "follows,leaving".</summary>
    public string MutedPushes { get; set; } = "";
    /// <summary>NOTIFY-22: from when to when, in the server's time, its messages wait; null: they never do.</summary>
    public TimeOnly? QuietStart { get; set; }
    public TimeOnly? QuietEnd { get; set; }

    /// <summary>CAL-05: what is behind its own calendar link; empty: it has none.</summary>
    public string CalendarKey { get; set; } = "";

    /// <summary>USERS-44: how others know it at a glance: names the UI has a colour and a picture for; empty: its first letter.</summary>
    public string Colour { get; set; } = "";
    public string Icon { get; set; } = "";
    /// <summary>MEDIA-93: the others see on a title's page that this account gave it a thumb up.</summary>
    public bool ShowsThumbs { get; set; }
    /// <summary>PLAY-54: its ListenBrainz user token, for sending what it plays there; empty: nothing is sent. Never given out.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string ListenBrainzToken { get; set; } = "";

    /// <summary>AUTH-15: asked for when someone switches to this account on a shared device, as bcrypt; null: nothing is.</summary>
    public string? PinHash { get; set; }

    /// <summary>AUTH-04: base32 TOTP secret, set once a code has been verified. Null = 2FA off.</summary>
    public string? TotpSecret { get; set; }

    /// <summary>AUTH-16: what is left of the recovery codes, as <see cref="RnHuntarr.RecoveryCodes"/> keeps them; null: never made.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string? RecoveryCodes { get; set; }

    /// <summary>A secret handed out by 2FA setup that hasn't been verified yet.</summary>
    public string? TotpPendingSecret { get; set; }

    /// <summary>The 30-second step of the last accepted code, so a code can't be used twice.</summary>
    public long TotpLastStep { get; set; }
}
