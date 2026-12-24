using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;

namespace Lunair.Identity.Administration;

public sealed class UserForm
{
    public string? Email { get; set; }

    /// <summary>Confirms the email without asking the person to open a link.</summary>
    public bool SkipVerification { get; set; }
}

/// <summary>What administrators can do to an account. Every change is logged in the same transaction.</summary>
public sealed class UserAdministration(
    ApplicationDbContext db,
    UserManager<ApplicationUser> users,
    IOpenIddictAuthorizationManager authorizations,
    IOpenIddictTokenManager tokens,
    IConfiguration configuration,
    ActivityLog log)
{
    /// <summary>The first password of every user added by an administrator.</summary>
    public const string DefaultPasswordSetting = "Users:DefaultPassword";

    /// <summary>The size of Identity's email column.</summary>
    public const int MaxEmailLength = 256;

    /// <returns>Why users can't be added, or null if the default password is set and strong enough.</returns>
    public async Task<string?> FindDefaultPasswordProblemAsync()
    {
        var password = configuration[DefaultPasswordSetting];
        if (string.IsNullOrEmpty(password))
        {
            return "It isn’t set.";
        }

        foreach (var validator in users.PasswordValidators)
        {
            var result = await validator.ValidateAsync(users, new ApplicationUser(), password);
            if (!result.Succeeded)
            {
                return string.Join(" ", result.Errors.Select(error => error.Description));
            }
        }

        return null;
    }

    /// <summary>Adds an account with the default password. Check first that there is no problem with it.</summary>
    /// <returns>The account, or what is wrong with the form.</returns>
    public async Task<(ApplicationUser? User, List<FieldProblem> Problems)> CreateAsync(ClaimsPrincipal administrator, UserForm form)
    {
        var email = form.Email?.Trim() ?? "";
        if (email.Length > MaxEmailLength || !new EmailAddressAttribute().IsValid(email))
        {
            return (null, [new("email", "Enter an email address", "Enter an email address, like name@example.com.")]);
        }

        if (await users.FindByNameAsync(email) is not null || await users.FindByEmailAsync(email) is not null)
        {
            return (null, [new("email", "Use another email address", $"{email} already has an account.")]);
        }

        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = form.SkipVerification };
        await using var transaction = await db.Database.BeginTransactionAsync();
        var result = await users.CreateAsync(user, configuration[DefaultPasswordSetting]!);
        if (result.Errors.Any(error => error.Code == nameof(IdentityErrorDescriber.InvalidUserName)))
        {
            return (null, [new("email", "Use another email address",
                "Use only unaccented letters, numbers and the symbols - . _ + before the @.")]);
        }

        result.ThrowIfFailed();
        log.Record(administrator, ActivityAction.UserCreated, user, form.SkipVerification ? "Skipped email verification." : null);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return (user, []);
    }

    /// <returns>False, changing nothing, if it would remove the last administrator.</returns>
    public async Task<bool> SetRolesAsync(ClaimsPrincipal administrator, ApplicationUser user, IReadOnlyCollection<string> roles)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        await WaitForOtherAdministratorChangesAsync();

        var current = await users.GetRolesAsync(user);
        // Ignores roles that were deleted while the page was open.
        var wanted = await db.Roles.Where(role => roles.Contains(role.Name!)).Select(role => role.Name!).ToListAsync();
        var added = wanted.Except(current).Order().ToList();
        var removed = current.Except(wanted).Order().ToList();

        if (removed.Contains(AdminArea.Role) && !await HasOtherAdministratorAsync(user))
        {
            return false;
        }

        if (added.Count + removed.Count == 0)
        {
            return true;
        }

        (await users.RemoveFromRolesAsync(user, removed)).ThrowIfFailed();
        (await users.AddToRolesAsync(user, added)).ThrowIfFailed();
        log.Record(administrator, ActivityAction.RolesChanged, user, Describe(added, removed));
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return true;
    }

    /// <returns>False, changing nothing, if it would lock the last administrator.</returns>
    public async Task<bool> LockAsync(ClaimsPrincipal administrator, ApplicationUser user)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        await WaitForOtherAdministratorChangesAsync();

        if (await users.IsInRoleAsync(user, AdminArea.Role) && !await HasOtherAdministratorAsync(user))
        {
            return false;
        }

        (await users.SetLockoutEnabledAsync(user, true)).ThrowIfFailed();
        (await users.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue)).ThrowIfFailed();
        await EndSessionsAsync(user);
        log.Record(administrator, ActivityAction.AccountLocked, user);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return true;
    }

    public async Task UnlockAsync(ClaimsPrincipal administrator, ApplicationUser user)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        (await users.SetLockoutEndDateAsync(user, null)).ThrowIfFailed();
        (await users.ResetAccessFailedCountAsync(user)).ThrowIfFailed();
        log.Record(administrator, ActivityAction.AccountUnlocked, user);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    public async Task ResetTwoFactorAsync(ClaimsPrincipal administrator, ApplicationUser user)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        (await users.SetTwoFactorEnabledAsync(user, false)).ThrowIfFailed();
        (await users.ResetAuthenticatorKeyAsync(user)).ThrowIfFailed();
        // Removes the old recovery codes. Otherwise they would work again once two-factor is back on.
        await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 0);
        log.Record(administrator, ActivityAction.TwoFactorReset, user);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    public async Task SignOutEverywhereAsync(ClaimsPrincipal administrator, ApplicationUser user)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        await EndSessionsAsync(user);
        log.Record(administrator, ActivityAction.SignedOutEverywhere, user);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    // Apps can't refresh their access after this. Access tokens they already have work until they expire.
    private async Task EndSessionsAsync(ApplicationUser user)
    {
        (await users.UpdateSecurityStampAsync(user)).ThrowIfFailed();
        await authorizations.RevokeBySubjectAsync(user.Id);
        await tokens.RevokeBySubjectAsync(user.Id);
    }

    // Without this, two administrators could remove each other at the same moment and leave none.
    private async Task WaitForOtherAdministratorChangesAsync() => await db.Database.ExecuteSqlAsync(
        $"""SELECT 1 FROM "AspNetRoles" WHERE "Name" = {AdminArea.Role} FOR UPDATE""");

    // An administrator who can't sign in, because of an unconfirmed email or an administrator's lock, doesn't count.
    private Task<bool> HasOtherAdministratorAsync(ApplicationUser user)
    {
        DateTimeOffset? untilUnlocked = DateTimeOffset.MaxValue;
        return (from userRole in db.UserRoles
                join role in db.Roles on userRole.RoleId equals role.Id
                join other in db.Users on userRole.UserId equals other.Id
                where role.Name == AdminArea.Role
                    && other.Id != user.Id && other.EmailConfirmed && other.LockoutEnd != untilUnlocked
                select other).AnyAsync();
    }

    private static string Describe(List<string> added, List<string> removed) => string.Join(" ",
        new[] { ("Added", Roles: added), ("Removed", Roles: removed) }
            .Where(change => change.Roles.Count > 0)
            .Select(change => $"{change.Item1} {string.Join(", ", change.Roles)}."));
}
