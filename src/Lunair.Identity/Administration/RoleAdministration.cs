using System.Security.Claims;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.Identity;

namespace Lunair.Identity.Administration;

/// <summary>Creates, renames and deletes roles. Every change is logged in the same transaction.</summary>
public sealed class RoleAdministration(ApplicationDbContext db, RoleManager<IdentityRole> roles, ActivityLog log)
{
    public const int MaxNameLength = 256;

    /// <summary>The Administrator role opens the Admin area, so it can't be renamed or deleted.</summary>
    public static bool IsBuiltIn(IdentityRole role) => role.Name == AdminArea.Role;

    /// <returns>What is wrong with the name, or null if the role was created.</returns>
    public Task<string?> CreateAsync(ClaimsPrincipal administrator, string? name) =>
        SaveAsync(name, async trimmed =>
        {
            var role = new IdentityRole(trimmed);
            (await roles.CreateAsync(role)).ThrowIfFailed();
            log.Record(administrator, ActivityAction.RoleCreated, role);
        });

    /// <returns>What is wrong with the name, or null if the role was renamed.</returns>
    public Task<string?> RenameAsync(ClaimsPrincipal administrator, IdentityRole role, string? name) =>
        SaveAsync(name, async trimmed =>
        {
            RefuseBuiltIn(role);
            var oldName = role.Name;
            if (oldName == trimmed)
            {
                return;
            }

            (await roles.SetRoleNameAsync(role, trimmed)).ThrowIfFailed();
            (await roles.UpdateAsync(role)).ThrowIfFailed();
            log.Record(administrator, ActivityAction.RoleRenamed, role, $"Was {oldName}.");
        }, role);

    public async Task DeleteAsync(ClaimsPrincipal administrator, IdentityRole role)
    {
        RefuseBuiltIn(role);
        await using var transaction = await db.Database.BeginTransactionAsync();
        (await roles.DeleteAsync(role)).ThrowIfFailed();
        log.Record(administrator, ActivityAction.RoleDeleted, role);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    private async Task<string?> SaveAsync(string? name, Func<string, Task> save, IdentityRole? existing = null)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return "Enter a name for the role.";
        }

        if (name.Length > MaxNameLength)
        {
            return $"Use at most {MaxNameLength} characters.";
        }

        if (await roles.FindByNameAsync(name) is { } sameName && sameName.Id != existing?.Id)
        {
            return $"There’s already a role called “{sameName.Name}”.";
        }

        await using var transaction = await db.Database.BeginTransactionAsync();
        await save(name);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return null;
    }

    private static void RefuseBuiltIn(IdentityRole role)
    {
        if (IsBuiltIn(role))
        {
            throw new InvalidOperationException("The Administrator role can't be changed.");
        }
    }
}
