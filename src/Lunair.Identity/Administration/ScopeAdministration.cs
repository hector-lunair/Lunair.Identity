using System.Security.Claims;
using System.Text.RegularExpressions;
using Lunair.Identity.Data;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Lunair.Identity.Administration;

/// <summary>A scope that apps can be allowed to ask for.</summary>
/// <param name="Value">What apps send, such as "orders.read".</param>
public sealed record ScopeOption(string Value, string Name, string? Description);

/// <summary>A scope created in the Admin area.</summary>
public sealed record ApiScope(object Entity, string Id, OpenIddictScopeDescriptor Settings)
{
    public string Value => Settings.Name!;
    public string Name => Settings.DisplayName ?? Value;
    public IEnumerable<string> Apis => Settings.Resources.Order();
}

public sealed class ScopeForm
{
    public string? Name { get; set; }
    public string? Value { get; set; }
    public string? Description { get; set; }

    /// <summary>One per line.</summary>
    public string? Apis { get; set; }
}

/// <summary>
/// Creates, changes and deletes the scopes that give access to APIs. Every change is logged in the same
/// transaction. OpenIddict has no separate record for an API: each scope lists the ones that accept it.
/// </summary>
public sealed partial class ScopeAdministration(
    ApplicationDbContext db, IOpenIddictScopeManager scopes, IOpenIddictApplicationManager apps, ActivityLog log)
{
    public const int MaxLength = 200;

    /// <summary>Handled by the server itself, so they aren't in the database.</summary>
    public static readonly IReadOnlyList<ScopeOption> BuiltIn =
    [
        new(Scopes.Profile, "Profile", "Username"),
        new(Scopes.Email, "Email", "Email address, and whether it’s confirmed"),
        new(Scopes.Roles, "Roles", "The person’s Lunair roles"),
        new(Scopes.OfflineAccess, "Stay signed in", "Lets the app renew access without asking again")
    ];

    // Standard names, which would be confusing if they gave access to an API.
    private static readonly string[] Reserved =
        [.. BuiltIn.Select(scope => scope.Value), Scopes.OpenId, Scopes.Address, Scopes.Phone];

    /// <summary>What a client app needs to be allowed to ask for a scope.</summary>
    public static string ToPermission(string scope) =>
        scope == Scopes.OfflineAccess ? Permissions.GrantTypes.RefreshToken : Permissions.Prefixes.Scope + scope;

    public async Task<List<ApiScope>> ListAsync()
    {
        var list = new List<ApiScope>();
        foreach (var entity in await scopes.ListAsync(null, null).ToListAsync())
        {
            list.Add(await ReadAsync(entity));
        }

        return [.. list.OrderBy(scope => scope.Name, StringComparer.OrdinalIgnoreCase)];
    }

    public async Task<List<ScopeOption>> ListOptionsAsync() =>
        [.. BuiltIn, .. (await ListAsync()).Select(scope => new ScopeOption(scope.Value, scope.Name, scope.Settings.Description))];

    public async Task<ApiScope?> FindAsync(string id) =>
        await scopes.FindByIdAsync(id) is { } entity ? await ReadAsync(entity) : null;

    /// <returns>What is wrong with the form. Empty if the scope was created.</returns>
    public async Task<List<FieldProblem>> CreateAsync(ClaimsPrincipal administrator, ScopeForm form)
    {
        var problems = Validate(form);
        var value = form.Value?.Trim() ?? "";
        if (value.Length > MaxLength || !ScopeFormat().IsMatch(value))
        {
            problems.Add(new("value", "Enter a scope",
                $"Use lowercase letters, numbers, dots, colons, hyphens and underscores, up to {MaxLength} characters."));
        }
        else if (Reserved.Contains(value) || await scopes.FindByNameAsync(value) is not null)
        {
            problems.Add(new("value", "Choose a scope that isn’t in use", $"“{value}” already exists."));
        }

        if (problems.Count > 0)
        {
            return problems;
        }

        var settings = new OpenIddictScopeDescriptor { Name = value };
        Apply(form, settings);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var entity = await scopes.CreateAsync(settings);
        await RecordAsync(administrator, ActivityAction.ScopeCreated, await ReadAsync(entity),
            Forms.DescribeChange("APIs", [], settings.Resources));
        await transaction.CommitAsync();
        return problems;
    }

    /// <returns>What is wrong with the form. Empty if the scope was saved.</returns>
    public async Task<List<FieldProblem>> UpdateAsync(ClaimsPrincipal administrator, ApiScope scope, ScopeForm form)
    {
        var problems = Validate(form);
        if (problems.Count > 0)
        {
            return problems;
        }

        var (oldName, oldDescription, oldApis) = (scope.Name, scope.Settings.Description, scope.Apis.ToList());
        Apply(form, scope.Settings);
        var changes = new[]
        {
            oldName == scope.Name ? null : $"Name was {oldName}.",
            oldDescription == scope.Settings.Description ? null : "Changed the description.",
            Forms.DescribeChange("APIs", oldApis, scope.Apis)
        }.OfType<string>().ToList();
        if (changes.Count == 0)
        {
            return problems;
        }

        await using var transaction = await db.Database.BeginTransactionAsync();
        await scopes.UpdateAsync(scope.Entity, scope.Settings);
        await RecordAsync(administrator, ActivityAction.ScopeChanged, scope, string.Join(" ", changes));
        await transaction.CommitAsync();
        return problems;
    }

    /// <summary>Deletes the scope and takes it away from the apps that could ask for it.</summary>
    public async Task DeleteAsync(ClaimsPrincipal administrator, ApiScope scope)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var names = new List<string>();
        foreach (var app in await apps.ListAsync(null, null).ToListAsync())
        {
            var settings = new OpenIddictApplicationDescriptor();
            await apps.PopulateAsync(settings, app);
            if (settings.Permissions.Remove(ToPermission(scope.Value)))
            {
                await apps.UpdateAsync(app, settings);
                names.Add(settings.DisplayName ?? settings.ClientId!);
            }
        }

        await scopes.DeleteAsync(scope.Entity);
        await RecordAsync(administrator, ActivityAction.ScopeDeleted, scope, Forms.DescribeChange("Client apps", names, []));
        await transaction.CommitAsync();
    }

    private static List<FieldProblem> Validate(ScopeForm form)
    {
        var problems = new List<FieldProblem>();
        if (string.IsNullOrWhiteSpace(form.Name))
        {
            problems.Add(new("name", "Enter a name", "Enter a name."));
        }
        else if (form.Name.Trim().Length > MaxLength)
        {
            problems.Add(new("name", "Use a shorter name", $"Use at most {MaxLength} characters."));
        }

        if (form.Description?.Trim().Length > MaxLength)
        {
            problems.Add(new("description", "Use a shorter description", $"Use at most {MaxLength} characters."));
        }

        var apis = form.Apis.ToLines();
        if (apis.Count == 0)
        {
            problems.Add(new("apis", "Enter at least one API", "Enter at least one API. Without it, no API would accept the scope."));
        }
        else if (apis.Find(api => api.Length > MaxLength || api.Any(char.IsWhiteSpace)) is { } invalid)
        {
            problems.Add(new("apis", "Fix the API name", $"“{invalid}” can’t contain spaces or be longer than {MaxLength} characters."));
        }

        return problems;
    }

    private static void Apply(ScopeForm form, OpenIddictScopeDescriptor settings)
    {
        settings.DisplayName = form.Name!.Trim();
        settings.Description = string.IsNullOrWhiteSpace(form.Description) ? null : form.Description.Trim();
        settings.Resources.Clear();
        settings.Resources.UnionWith(form.Apis.ToLines());
    }

    private async Task<ApiScope> ReadAsync(object entity)
    {
        var settings = new OpenIddictScopeDescriptor();
        await scopes.PopulateAsync(settings, entity);
        return new ApiScope(entity, (await scopes.GetIdAsync(entity))!, settings);
    }

    private async Task RecordAsync(ClaimsPrincipal administrator, ActivityAction action, ApiScope scope, string? details)
    {
        log.Record(administrator, action, ActivityTarget.Scope, scope.Id, scope.Value, details);
        await db.SaveChangesAsync();
    }

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9.:_-]*[a-z0-9])?\z")]
    private static partial Regex ScopeFormat();
}
