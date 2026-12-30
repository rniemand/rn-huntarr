using System.Net.Sockets;
using MySql.Data.MySqlClient;

namespace RnHuntarr.Data;

/// <summary>DB-14: tells a MariaDB server that is away (stopped, restarting, full) from a query that is wrong.</summary>
public static class DatabaseOutage
{
    public const string Message = "RnHuntarr can't reach its database.";
    /// <summary>On the 503 a request gets meanwhile, so the UI can tell it from an *arr's.</summary>
    public const string Header = "X-Database-Down";

    public static bool Is(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
            // too many connections, no host answers, shutting down, connection killed; a dropped connection only shows as the I/O error inside
            if (e is MySqlException m && (m.Number is 1040 or 1042 or 1053 or 1927 || Dropped(m.InnerException))) return true;
        return false;
    }

    private static bool Dropped(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
            if (e is IOException or SocketException) return true;
        return false;
    }
}
