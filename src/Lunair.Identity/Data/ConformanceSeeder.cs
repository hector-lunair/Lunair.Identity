using Microsoft.AspNetCore.Identity;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Lunair.Identity.Data;

/// <summary>
/// Registers the user and clients that the OpenID conformance tests need. Their passwords are public and
/// the clients don't need PKCE, so this only runs in Development, and only when the setting is on.
/// </summary>
public static class ConformanceSeeder
{
    public const string EnabledSetting = "Conformance:Enabled";
    public const string Email = "conformance@example.com";

    public static readonly string[] ClientIds = ["conformance-1", "conformance-2"];

    public static async Task SeedAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();

        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        if (await users.FindByEmailAsync(Email) is null)
        {
            var result = await users.CreateAsync(
                new ApplicationUser { UserName = Email, Email = Email, EmailConfirmed = true }, "Conformance-l0cal");
            if (!result.Succeeded)
            {
                throw new InvalidOperationException($"The conformance user can't be created: {result}");
            }
        }

        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        foreach (var clientId in ClientIds)
        {
            if (await applications.FindByClientIdAsync(clientId) is null)
            {
                await applications.CreateAsync(CreateClient(clientId));
            }
        }
    }

    private static OpenIddictApplicationDescriptor CreateClient(string clientId)
    {
        var client = new OpenIddictApplicationDescriptor
        {
            ClientId = clientId,
            ClientSecret = $"{clientId}-local-only",
            DisplayName = "OpenID conformance tests",
            ClientType = ClientTypes.Confidential,
            ConsentType = ConsentTypes.Implicit,
            Permissions =
            {
                Permissions.Endpoints.Authorization,
                Permissions.Endpoints.Token,
                Permissions.GrantTypes.AuthorizationCode,
                Permissions.GrantTypes.RefreshToken,
                Permissions.ResponseTypes.Code,
                Permissions.Scopes.Email,
                Permissions.Scopes.Profile
            }
        };

        // conformance/run.mjs runs four tests at a time, each with its own address.
        client.RedirectUris.UnionWith(Enumerable.Range(1, 4)
            .Select(lane => new Uri($"https://localhost.emobix.co.uk:8443/test/a/lunair-{lane}/callback")));
        return client;
    }
}
