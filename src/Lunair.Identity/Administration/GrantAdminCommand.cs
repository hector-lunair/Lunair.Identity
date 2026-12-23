using Lunair.Identity.Data;
using Microsoft.AspNetCore.Identity;

namespace Lunair.Identity.Administration;

/// <summary>
/// Makes an existing account an administrator: <c>dotnet Lunair.Identity.dll grant-admin user@example.com</c>.
/// Needed for the first one, because only administrators can open the Admin area.
/// </summary>
public static class GrantAdminCommand
{
    public const string Name = "grant-admin";

    /// <returns>The process exit code.</returns>
    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter output)
    {
        if (args is not [_, var email])
        {
            await output.WriteLineAsync($"Usage: {Name} <email>");
            return 1;
        }

        await using var scope = services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await users.FindByEmailAsync(email);
        if (user is null)
        {
            await output.WriteLineAsync($"No account uses {email}. Create it on the sign-in site first.");
            return 1;
        }

        if (!user.EmailConfirmed)
        {
            await output.WriteLineAsync($"{email} isn't confirmed yet. Confirm it first.");
            return 1;
        }

        if (await users.IsInRoleAsync(user, AdminArea.Role))
        {
            await output.WriteLineAsync($"{email} is already an administrator.");
            return 0;
        }

        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();

        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        if (!await roles.RoleExistsAsync(AdminArea.Role))
        {
            ThrowIfFailed(await roles.CreateAsync(new IdentityRole(AdminArea.Role)));
        }

        ThrowIfFailed(await users.AddToRoleAsync(user, AdminArea.Role));
        scope.ServiceProvider.GetRequiredService<ActivityLog>()
            .Record(administrator: null, ActivityAction.RoleAssigned, user, AdminArea.Role);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();

        await output.WriteLineAsync($"{email} is now an administrator.");
        if (!user.TwoFactorEnabled)
        {
            await output.WriteLineAsync(
                "The Admin area needs two-factor: turn it on at /Identity/Account/Manage/TwoFactorAuthentication, then sign in again.");
        }

        return 0;
    }

    private static void ThrowIfFailed(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(string.Join(" ", result.Errors.Select(error => error.Description)));
        }
    }
}
