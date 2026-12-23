using System.Security.Claims;
using System.Text.RegularExpressions;
using Lunair.Identity.Data;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Lunair.Identity.Administration;

/// <summary>An app that people can sign in to with their Lunair account.</summary>
public sealed record ClientApp(object Entity, string Id, OpenIddictApplicationDescriptor Settings)
{
    public string ClientId => Settings.ClientId!;
    public string Name => Settings.DisplayName ?? ClientId;
    public IEnumerable<string> RedirectAddresses => Settings.RedirectUris.Select(uri => uri.OriginalString);
    public IEnumerable<string> PostLogoutAddresses => Settings.PostLogoutRedirectUris.Select(uri => uri.OriginalString);

    public bool Allows(string scope) => Settings.Permissions.Contains(ScopeAdministration.ToPermission(scope));
}

public sealed class ClientAppForm
{
    public string? Name { get; set; }
    public string? ClientId { get; set; }

    /// <summary>One per line.</summary>
    public string? RedirectAddresses { get; set; }

    /// <summary>One per line.</summary>
    public string? PostLogoutAddresses { get; set; }

    public List<string> Scopes { get; set; } = [];
}

/// <summary>
/// Registers, changes and deletes client apps. Every change is logged in the same transaction.
/// Apps have no secret and must use the authorization code flow with PKCE.
/// </summary>
public sealed partial class ClientAppAdministration(
    ApplicationDbContext db, IOpenIddictApplicationManager apps, ScopeAdministration scopes,
    ActivityLog log, IHostEnvironment environment)
{
    public const int MaxLength = 100;

    public async Task<List<ClientApp>> ListAsync()
    {
        var list = new List<ClientApp>();
        foreach (var entity in await apps.ListAsync(null, null).ToListAsync())
        {
            list.Add(await ReadAsync(entity));
        }

        return [.. list.OrderBy(app => app.Name, StringComparer.OrdinalIgnoreCase)];
    }

    public async Task<ClientApp?> FindAsync(string id) =>
        await apps.FindByIdAsync(id) is { } entity ? await ReadAsync(entity) : null;

    /// <returns>What is wrong with the form. Empty if the app was added.</returns>
    public async Task<List<FieldProblem>> CreateAsync(ClaimsPrincipal administrator, ClientAppForm form)
    {
        var problems = Validate(form);
        var clientId = form.ClientId?.Trim() ?? "";
        if (clientId.Length > MaxLength || !ClientIdFormat().IsMatch(clientId))
        {
            problems.Insert(ProblemsWithName(problems), new("clientId", "Enter a client ID",
                $"Use lowercase letters, numbers and hyphens, up to {MaxLength} characters."));
        }
        else if (await apps.FindByClientIdAsync(clientId) is not null)
        {
            problems.Insert(ProblemsWithName(problems), new("clientId", "Choose a client ID that isn’t in use",
                $"“{clientId}” already belongs to another app."));
        }

        if (problems.Count > 0)
        {
            return problems;
        }

        var settings = new OpenIddictApplicationDescriptor
        {
            ClientId = clientId,
            ClientType = ClientTypes.Public,
            // There is no consent page, so only Lunair's own apps can be registered.
            ConsentType = ConsentTypes.Implicit,
            Permissions =
            {
                Permissions.Endpoints.Authorization,
                Permissions.Endpoints.EndSession,
                Permissions.Endpoints.Token,
                Permissions.GrantTypes.AuthorizationCode,
                Permissions.ResponseTypes.Code
            },
            Requirements = { Requirements.Features.ProofKeyForCodeExchange }
        };
        await ApplyAsync(form, settings);
        settings.ApplicationType = settings.RedirectUris.All(uri => uri.Scheme is "https" or "http")
            ? ApplicationTypes.Web
            : ApplicationTypes.Native;

        await using var transaction = await db.Database.BeginTransactionAsync();
        var app = await ReadAsync(await apps.CreateAsync(settings));
        await RecordAsync(administrator, ActivityAction.AppAdded, app,
            Forms.DescribeChange("Redirect addresses", [], app.RedirectAddresses));
        await transaction.CommitAsync();
        return problems;
    }

    /// <returns>What is wrong with the form. Empty if the app was saved.</returns>
    public async Task<List<FieldProblem>> UpdateAsync(ClaimsPrincipal administrator, ClientApp app, ClientAppForm form)
    {
        var problems = Validate(form);
        if (problems.Count > 0)
        {
            return problems;
        }

        var oldName = app.Name;
        var (oldRedirects, oldPostLogouts) = (app.RedirectAddresses.ToList(), app.PostLogoutAddresses.ToList());
        var options = (await scopes.ListOptionsAsync()).Select(scope => scope.Value).ToList();
        var oldScopes = options.Where(app.Allows).ToList();
        await ApplyAsync(form, app.Settings);
        var changes = new[]
        {
            oldName == app.Name ? null : $"Name was {oldName}.",
            Forms.DescribeChange("Redirect addresses", oldRedirects, app.RedirectAddresses),
            Forms.DescribeChange("Post-logout addresses", oldPostLogouts, app.PostLogoutAddresses),
            Forms.DescribeChange("Scopes", oldScopes, options.Where(app.Allows))
        }.OfType<string>().ToList();
        if (changes.Count == 0)
        {
            return problems;
        }

        await using var transaction = await db.Database.BeginTransactionAsync();
        await apps.UpdateAsync(app.Entity, app.Settings);
        await RecordAsync(administrator, ActivityAction.AppChanged, app, string.Join(" ", changes));
        await transaction.CommitAsync();
        return problems;
    }

    /// <summary>Deletes the app with its tokens, so nobody can renew their access to it.</summary>
    public async Task DeleteAsync(ClaimsPrincipal administrator, ClientApp app)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        await apps.DeleteAsync(app.Entity);
        await RecordAsync(administrator, ActivityAction.AppDeleted, app, null);
        await transaction.CommitAsync();
    }

    private static int ProblemsWithName(List<FieldProblem> problems) => problems.Count(problem => problem.Field == "name");

    private List<FieldProblem> Validate(ClientAppForm form)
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

        var redirects = form.RedirectAddresses.ToLines();
        if (redirects.Count == 0)
        {
            problems.Add(new("redirectAddresses", "Enter a redirect address", "Enter at least one address."));
        }

        AddAddressProblem("redirectAddresses", "Fix the redirect address", redirects);
        AddAddressProblem("postLogoutAddresses", "Fix the post-logout address", form.PostLogoutAddresses.ToLines());
        return problems;

        void AddAddressProblem(string field, string summary, List<string> addresses)
        {
            if (addresses.Select(FindAddressProblem).FirstOrDefault(problem => problem is not null) is { } text)
            {
                problems.Add(new(field, summary, text));
            }
        }
    }

    // Sign-in codes are sent to these addresses, so they must only be able to reach the app.
    private string? FindAddressProblem(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString())
        {
            return $"“{address}” isn’t a complete address.";
        }

        if (uri.Fragment.Length > 0 || uri.UserInfo.Length > 0)
        {
            return $"“{address}” can’t contain # or a username.";
        }

        if (uri is { IsLoopback: true, Scheme: "https" or "http" })
        {
            return environment.IsDevelopment() ? null : $"“{address}” only works on a developer’s computer.";
        }

        // An app's own scheme is a reversed domain, like com.lunair.app. This also refuses javascript: and data:.
        return uri.Scheme == "https" || uri.Scheme.Contains('.')
            ? null
            : $"“{address}” must start with https:// or the app’s own scheme, such as com.lunair.app:/";
    }

    private async Task ApplyAsync(ClientAppForm form, OpenIddictApplicationDescriptor settings)
    {
        settings.DisplayName = form.Name!.Trim();
        Replace(settings.RedirectUris, form.RedirectAddresses);
        Replace(settings.PostLogoutRedirectUris, form.PostLogoutAddresses);

        // Leaves out scopes that were deleted while the page was open.
        foreach (var scope in await scopes.ListOptionsAsync())
        {
            var permission = ScopeAdministration.ToPermission(scope.Value);
            if (form.Scopes.Contains(scope.Value))
            {
                settings.Permissions.Add(permission);
            }
            else
            {
                settings.Permissions.Remove(permission);
            }
        }

        static void Replace(HashSet<Uri> uris, string? text)
        {
            uris.Clear();
            uris.UnionWith(text.ToLines().Select(line => new Uri(line)));
        }
    }

    private async Task<ClientApp> ReadAsync(object entity)
    {
        var settings = new OpenIddictApplicationDescriptor();
        await apps.PopulateAsync(settings, entity);
        return new ClientApp(entity, (await apps.GetIdAsync(entity))!, settings);
    }

    private async Task RecordAsync(ClaimsPrincipal administrator, ActivityAction action, ClientApp app, string? details)
    {
        log.Record(administrator, action, ActivityTarget.App, app.Id, app.Name, details);
        await db.SaveChangesAsync();
    }

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]*[a-z0-9])?\z")]
    private static partial Regex ClientIdFormat();
}
