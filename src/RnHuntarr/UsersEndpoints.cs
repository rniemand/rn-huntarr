using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using RnHuntarr.Data;

namespace RnHuntarr;

public sealed record AccountDto(int Id, string Username, UserRole Role, bool TwoFactorEnabled, bool MustChangePassword, DateTime CreatedAt);

/// <summary>Role: a user unless given (USERS-13).</summary>
public sealed record NewAccount(string? Username, string? Password, UserRole? Role);

public sealed record RoleChange(UserRole? Role);

public sealed record FirstPassword(string? Password);

/// <summary>USERS-12..17: an admin's care of the other accounts. The routes are admin-only by default (USERS-07) and need a real session, not a bypass.</summary>
public static class UsersEndpoints
{
    public static void MapUsersEndpoints(this WebApplication app)
    {
        var users = app.MapGroup("/api/users").AddEndpointFilter(UserEndpoints.NeedsSession);

        users.MapGet("", async (HuntarrDb db) => (await db.Users.AsNoTracking().ToListAsync())
            .OrderBy(u => u.Username, StringComparer.OrdinalIgnoreCase).Select(Dto).ToList());

        users.MapPost("", async (NewAccount body, HttpContext ctx, HuntarrDb db, TimeProvider clock, ILoggerFactory logs) =>
        {
            if (await db.GeneralSettings.Select(g => g.AuthMode).SingleAsync() != "login") // USERS-06
                return Results.Conflict(new { error = "Set Sign-in to Login first (Settings, Security): otherwise people get in without an account." });
            var errors = new Dictionary<string, string[]>();
            var username = body.Username?.Trim() ?? "";
            var role = body.Role ?? UserRole.User;
            if (await Auth.NameProblem(db, username, 0) is { } problem) errors["username"] = [problem];
            if (!Auth.IsPassword(body.Password)) errors["password"] = [Auth.PasswordRule];
            if (!Enum.IsDefined(role)) errors["role"] = [RoleRule];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var user = new User
            {
                Username = username, Role = role, PasswordHash = Auth.HashPassword(body.Password!), MustChangePassword = true, CreatedAt = clock.GetUtcNow().UtcDateTime,
            };
            db.Users.Add(user);
            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException) when (db.Users.Any(u => u.Username == username)) // added twice at once
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["username"] = ["Another account has this name."] });
            }
            Log(logs).LogInformation("{Admin} added the account {Username} ({Role})", Admin(ctx), username, role);
            return Results.Created($"/api/users/{user.Id}", Dto(user));
        }).RequireRateLimiting(Auth.LoginLimit);

        users.MapPut("/{id:int}/role", (int id, RoleChange body, HttpContext ctx, HuntarrDb db, ILoggerFactory logs) => Change(id, ctx, db, async user =>
        {
            if (body.Role is not { } role || !Enum.IsDefined(role)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["role"] = [RoleRule] });
            if (user.Role == role) return Results.NoContent();
            (user.Role, user.SecurityStamp) = (role, NewStamp()); // USERS-04
            await db.SaveChangesAsync();
            Log(logs).LogInformation("{Admin} changed the role of {Username} to {Role}", Admin(ctx), user.Username, role);
            return Results.NoContent();
        }));

        users.MapPut("/{id:int}/password", (int id, FirstPassword body, HttpContext ctx, HuntarrDb db, ILoggerFactory logs) => Change(id, ctx, db, async user =>
        {
            if (!Auth.IsPassword(body.Password)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["password"] = [Auth.PasswordRule] });
            (user.PasswordHash, user.MustChangePassword, user.SecurityStamp) = (Auth.HashPassword(body.Password!), true, NewStamp());
            await db.SaveChangesAsync();
            Log(logs).LogInformation("{Admin} reset the password of {Username}", Admin(ctx), user.Username);
            return Results.NoContent();
        })).RequireRateLimiting(Auth.LoginLimit);

        users.MapDelete("/{id:int}/two-factor", (int id, HttpContext ctx, HuntarrDb db, ILoggerFactory logs) => Change(id, ctx, db, async user =>
        {
            (user.TotpSecret, user.TotpPendingSecret, user.TotpLastStep) = (null, null, 0);
            await db.SaveChangesAsync();
            Log(logs).LogInformation("{Admin} turned off two-factor sign-in for {Username}", Admin(ctx), user.Username);
            return Results.NoContent();
        }));

        users.MapDelete("/{id:int}", (int id, HttpContext ctx, HuntarrDb db, ILoggerFactory logs) => Change(id, ctx, db, async user =>
        {
            await using (var all = await db.Database.BeginTransactionAsync())
            {
                await db.Users.Where(u => u.Id == id).ExecuteDeleteAsync();
                await DeleteData(db, id);
                await all.CommitAsync();
            }
            Log(logs).LogInformation("{Admin} removed the account {Username}", Admin(ctx), user.Username);
            return Results.NoContent();
        }));
    }

    private const string RoleRule = "Choose admin or user.";
    private static AccountDto Dto(User u) => new(u.Id, u.Username, u.Role, u.TotpSecret is not null, u.MustChangePassword, u.CreatedAt);
    private static string NewStamp() => Guid.NewGuid().ToString("N");
    private static string Admin(HttpContext ctx) => ctx.User.FindFirstValue(ClaimTypes.Name)!;
    private static ILogger Log(ILoggerFactory logs) => logs.CreateLogger("RnHuntarr.Auth");

    /// <summary>USERS-02, USERS-14: any account but the first and your own.</summary>
    private static async Task<IResult> Change(int id, HttpContext ctx, HuntarrDb db, Func<User, Task<IResult>> change)
    {
        if (id == User.FirstId) return Results.Conflict(new { error = "The first account can't be changed by others." });
        if (id == Auth.Account(ctx)!.Id) return Results.Conflict(new { error = "Use the Account page for your own account." });
        return await db.Users.SingleOrDefaultAsync(u => u.Id == id) is { } user ? await change(user) : Results.NotFound(new { error = "This account is gone." });
    }

    /// <summary>USERS-15: the rows of every table with a <c>UserId</c>, found in the model, so a new one can't be forgotten.</summary>
    private static async Task DeleteData(HuntarrDb db, int id)
    {
        var sql = db.GetService<ISqlGenerationHelper>();
        foreach (var type in db.Model.GetEntityTypes())
            if (type.FindProperty("UserId") is { } user)
#pragma warning disable EF1002, EF1003 // the names come from the model
                await db.Database.ExecuteSqlRawAsync($"DELETE FROM {sql.DelimitIdentifier(type.GetTableName()!)} WHERE {sql.DelimitIdentifier(user.GetColumnName())} = {{0}}", id);
#pragma warning restore EF1002, EF1003
    }
}
