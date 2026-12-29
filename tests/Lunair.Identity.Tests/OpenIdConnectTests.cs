using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Lunair.Identity.Administration;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Lunair.Identity.Tests;

/// <summary>Uses the server the way the mobile app does: authorization code with PKCE, then refresh tokens.</summary>
public class OpenIdConnectTests(IdentityApp app)
{
    private const string ClientId = "lunair-mobile-dev";
    public const string RedirectUri = "com.lunair.app.dev:/callback";
    private const string Verifier = "a-code-verifier-that-is-at-least-43-characters-long";

    [Fact]
    public async Task Discovery_only_offers_the_supported_flows()
    {
        var response = await app.OpenBrowser().GetAsync("/.well-known/openid-configuration");
        var document = JsonElement.Parse(response.Body);

        Assert.Equal(["authorization_code", "refresh_token"], Strings("grant_types_supported"));
        Assert.Equal(["S256"], Strings("code_challenge_methods_supported"));

        IEnumerable<string?> Strings(string name) => document.GetProperty(name).EnumerateArray().Select(e => e.GetString());
    }

    [Fact]
    public async Task Signing_in_gives_the_app_tokens_for_the_user()
    {
        var email = await app.CreateUserAsync();
        var browser = app.OpenBrowser();
        var tokens = await GetTokensAsync(browser, email);

        var accessToken = new JsonWebToken(tokens.GetProperty("access_token").GetString());
        var idToken = new JsonWebToken(tokens.GetProperty("id_token").GetString());
        Assert.Equal(email, accessToken.GetClaim("email").Value);
        Assert.Equal(email, idToken.GetClaim("name").Value);
        Assert.Equal(accessToken.Subject, idToken.Subject);

        var (status, user) = await GetUserInfoAsync(browser, tokens);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(email, user.GetProperty("email").GetString());
        Assert.True(user.GetProperty("email_verified").GetBoolean());
    }

    [Fact]
    public async Task Email_is_left_out_unless_requested()
    {
        var browser = app.OpenBrowser();
        var tokens = await GetTokensAsync(browser, await app.CreateUserAsync(), ("scope", "openid"));

        Assert.False(new JsonWebToken(tokens.GetProperty("access_token").GetString()).TryGetClaim("email", out _));
        Assert.False((await GetUserInfoAsync(browser, tokens)).Body.TryGetProperty("email", out _));
    }

    [Fact]
    public async Task User_info_needs_a_token()
    {
        var response = await app.OpenBrowser().GetAsync("/connect/userinfo");

        Assert.Contains(response.Status, new[] { HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized });
    }

    [Fact]
    public async Task Refresh_token_gives_new_tokens()
    {
        var browser = app.OpenBrowser();
        var tokens = await GetTokensAsync(browser, await app.CreateUserAsync());

        var (status, refreshed) = await RefreshAsync(browser, tokens);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(refreshed.TryGetProperty("access_token", out _));
    }

    [Fact]
    public async Task Locked_account_cannot_refresh()
    {
        var email = await app.CreateUserAsync();
        var browser = app.OpenBrowser();
        var tokens = await GetTokensAsync(browser, email);
        await app.WithUsersAsync(async users =>
            await users.SetLockoutEndDateAsync((await users.FindByEmailAsync(email))!, DateTimeOffset.UtcNow.AddHours(1)));

        var (status, error) = await RefreshAsync(browser, tokens);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("invalid_grant", error.GetProperty("error").GetString());
    }

    [Theory]
    [InlineData("SignOutEverywhere")]
    [InlineData("Lock")]
    public async Task Administrator_can_end_a_users_sessions(string change)
    {
        var email = await app.CreateUserAsync();
        var browser = app.OpenBrowser();
        var tokens = await GetTokensAsync(browser, email);
        Assert.StartsWith(RedirectUri, (await browser.GetAsync(AuthorizeUrl())).Location);

        var (administrator, _, _) = await app.SignInAdministratorAsync();
        await administrator.SubmitAsync(
            await administrator.GetAsync($"/Admin/Users/Confirm/{await app.GetIdAsync(email)}/{change}"));

        // The app can't refresh, or use the browser's old session to get new tokens.
        Assert.Equal(HttpStatusCode.BadRequest, (await RefreshAsync(browser, tokens)).Status);
        Assert.Contains(Browser.LoginPath, (await browser.GetAsync(AuthorizeUrl())).Location);
    }

    [Fact]
    public async Task Scope_ties_the_token_to_its_api_until_it_is_taken_away()
    {
        var (orders, stock) = (await app.CreateScopeAsync("orders-api"), await app.CreateScopeAsync("stock-api"));
        var clientId = await app.CreateClientAppAsync(orders, stock, "email", "offline_access");
        var browser = app.OpenBrowser();
        var tokens = await GetTokensAsync(browser, await app.CreateUserAsync(),
            ("client_id", clientId), ("scope", $"openid email offline_access {orders} {stock}"));
        Assert.Equal(["orders-api", "stock-api"], AccessToken(tokens).Audiences.Order());

        // The scope now opens another API, and the app loses the other scope and the email.
        await ChangeAsync<ScopeAdministration>(async administration => await administration.UpdateAsync(new ClaimsPrincipal(),
            (await administration.ListAsync()).Single(s => s.Value == orders), new ScopeForm { Name = orders, Apis = "sales-api" }));
        await ChangeAsync<ClientAppAdministration>(async administration => await administration.UpdateAsync(new ClaimsPrincipal(),
            (await administration.ListAsync()).Single(a => a.ClientId == clientId),
            new ClientAppForm { Name = clientId, RedirectAddresses = RedirectUri, Scopes = [orders, "offline_access"] }));

        var (status, refreshed) = await RefreshAsync(browser, tokens, clientId);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["sales-api"], AccessToken(refreshed).Audiences);
        Assert.False(AccessToken(refreshed).TryGetClaim("email", out _));

        await ChangeAsync<ScopeAdministration>(async administration => await administration.DeleteAsync(new ClaimsPrincipal(),
            (await administration.ListAsync()).Single(s => s.Value == orders)));
        (status, refreshed) = await RefreshAsync(browser, refreshed, clientId);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Empty(AccessToken(refreshed).Audiences);
    }

    [Fact]
    public async Task App_can_only_ask_for_its_scopes()
    {
        var clientId = await app.CreateClientAppAsync("email");
        var other = await app.CreateScopeAsync("orders-api");

        foreach (var scope in new[] { "profile", "offline_access", other })
        {
            var response = await app.OpenBrowser().GetAsync(AuthorizeUrl(("client_id", clientId), ("scope", $"openid {scope}")));
            Assert.Contains("error", response.Location is null ? response.Body : Query(response).Keys.First());
            Assert.DoesNotContain(Browser.LoginPath, response.Location ?? "");
        }

        Assert.Contains(Browser.LoginPath,
            (await app.OpenBrowser().GetAsync(AuthorizeUrl(("client_id", clientId), ("scope", "openid email")))).Location);
    }

    [Fact]
    public async Task Deleted_app_loses_access()
    {
        var clientId = await app.CreateClientAppAsync("offline_access");
        var browser = app.OpenBrowser();
        (string, string?)[] overrides = [("client_id", clientId), ("scope", "openid offline_access")];
        var tokens = await GetTokensAsync(browser, await app.CreateUserAsync(), overrides);

        await ChangeAsync<ClientAppAdministration>(async administration => await administration.DeleteAsync(new ClaimsPrincipal(),
            (await administration.ListAsync()).Single(a => a.ClientId == clientId)));

        Assert.NotEqual(HttpStatusCode.OK, (await RefreshAsync(browser, tokens, clientId)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.GetAsync(AuthorizeUrl(overrides))).Status);
    }

    private static JsonWebToken AccessToken(JsonElement tokens) => new(tokens.GetProperty("access_token").GetString());

    private async Task ChangeAsync<T>(Func<T, Task> change) where T : notnull
    {
        await using var scope = app.Services.CreateAsyncScope();
        await change(scope.ServiceProvider.GetRequiredService<T>());
    }

    [Fact]
    public async Task Code_is_useless_without_the_verifier()
    {
        var browser = app.OpenBrowser();
        var code = await GetCodeAsync(browser, await app.CreateUserAsync());

        Assert.Equal(HttpStatusCode.BadRequest, (await ExchangeAsync(browser, code, new string('x', 50))).Status);
    }

    [Fact]
    public async Task Code_works_once()
    {
        var browser = app.OpenBrowser();
        var code = await GetCodeAsync(browser, await app.CreateUserAsync());

        Assert.Equal(HttpStatusCode.OK, (await ExchangeAsync(browser, code)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await ExchangeAsync(browser, code)).Status);
    }

    [Fact]
    public async Task Pkce_is_required()
    {
        await AssertPkceIsRequiredAsync(ClientId);
    }

    [Fact]
    public async Task Pkce_is_required_for_apps_added_by_administrators()
    {
        var clientId = await app.CreateClientAppAsync("email");
        await AssertPkceIsRequiredAsync(clientId);

        // Editing the app must not drop the requirement.
        await ChangeAsync<ClientAppAdministration>(async administration => await administration.UpdateAsync(new ClaimsPrincipal(),
            (await administration.ListAsync()).Single(a => a.ClientId == clientId),
            new ClientAppForm { Name = "Renamed", RedirectAddresses = RedirectUri }));
        await AssertPkceIsRequiredAsync(clientId);
    }

    private async Task AssertPkceIsRequiredAsync(string clientId)
    {
        var response = await app.OpenBrowser().GetAsync(AuthorizeUrl([("client_id", clientId), .. WithoutPkce]));

        Assert.Equal((HttpStatusCode.BadRequest, null), (response.Status, response.Location));
        Assert.Contains("error:invalid_request", response.Body);
        Assert.Contains("code_challenge", response.Body);
    }

    [Fact]
    public async Task Client_with_a_secret_can_be_registered_without_pkce()
    {
        var (clientId, secret) = ($"app-{Guid.NewGuid():N}", $"{Guid.NewGuid():N}");
        await ChangeAsync<IOpenIddictApplicationManager>(async applications =>
            await applications.CreateAsync(new OpenIddictApplicationDescriptor
            {
                ClientId = clientId,
                ClientSecret = secret,
                ClientType = ClientTypes.Confidential,
                ConsentType = ConsentTypes.Implicit,
                RedirectUris = { new Uri(RedirectUri) },
                Permissions =
                {
                    Permissions.Endpoints.Authorization,
                    Permissions.Endpoints.Token,
                    Permissions.GrantTypes.AuthorizationCode,
                    Permissions.ResponseTypes.Code
                }
            }));
        var browser = app.OpenBrowser();
        var code = await GetCodeAsync(browser, await app.CreateUserAsync(), [("client_id", clientId), .. WithoutPkce]);
        var parameters = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = RedirectUri, ["client_id"] = clientId
        };

        Assert.NotEqual(HttpStatusCode.OK, (await PostTokenAsync(browser, parameters)).Status);
        parameters["client_secret"] = secret;
        Assert.Equal(HttpStatusCode.OK, (await PostTokenAsync(browser, parameters)).Status);
    }

    private static (string Name, string? Value)[] WithoutPkce =>
        [("code_challenge", null), ("code_challenge_method", null), ("scope", "openid")];

    [Fact]
    public async Task Unknown_redirect_uri_is_refused()
    {
        var response = await app.OpenBrowser().GetAsync(AuthorizeUrl(("redirect_uri", "com.evil:/callback")));

        Assert.Equal(HttpStatusCode.BadRequest, response.Status);
        Assert.Null(response.Location);
    }

    [Fact]
    public async Task Request_objects_are_refused()
    {
        var response = await app.OpenBrowser().GetAsync(AuthorizeUrl(("request", "eyJhbGciOiJub25lIn0.e30.")));

        Assert.StartsWith(RedirectUri + "?", response.Location);
        Assert.Equal("request_not_supported", Query(response)["error"]);
        Assert.Equal("xyz", Query(response)["state"]);

        // The error must not be sent to an address that isn't the app's.
        response = await app.OpenBrowser().GetAsync(
            AuthorizeUrl(("request", "eyJhbGciOiJub25lIn0.e30."), ("redirect_uri", "com.evil:/callback")));
        Assert.Equal((HttpStatusCode.BadRequest, null), (response.Status, response.Location));
    }

    [Fact]
    public async Task Silent_sign_in_fails_without_a_session()
    {
        var response = await app.OpenBrowser().GetAsync(AuthorizeUrl(("prompt", "none")));

        Assert.Equal("login_required", Query(response)["error"]);
    }

    [Fact]
    public async Task Prompt_login_asks_again_once()
    {
        var email = await app.CreateUserAsync();
        var browser = app.OpenBrowser();
        await browser.SignInAsync(email);

        var response = await browser.GetAsync(AuthorizeUrl(("prompt", "login")));
        Assert.Contains(Browser.LoginPath, response.Location);

        response = await browser.SignInAsync(email, loginUrl: response.Location!);
        Assert.Contains("code", Query(await browser.GetAsync(response.Location!)).Keys);
    }

    [Fact]
    public async Task Abandoned_prompt_login_does_not_count_for_the_next_request()
    {
        var browser = app.OpenBrowser();
        await browser.SignInAsync(await app.CreateUserAsync());

        await browser.GetAsync(AuthorizeUrl(("prompt", "login"), ("state", "abandoned")));
        var response = await browser.GetAsync(AuthorizeUrl(("prompt", "login"), ("state", "other")));

        Assert.Contains(Browser.LoginPath, response.Location);
    }

    [Theory]
    [InlineData("prompt", "login")]
    [InlineData("max_age", "0")]
    public async Task Returning_without_signing_in_again_does_not_count(string name, string value)
    {
        var browser = app.OpenBrowser();
        await browser.SignInAsync(await app.CreateUserAsync());

        for (var attempt = 0; attempt < 2; attempt++)
        {
            Assert.Contains(Browser.LoginPath, (await browser.GetAsync(AuthorizeUrl((name, value)))).Location);
        }
    }

    [Fact]
    public async Task Max_age_counts_from_the_sign_in_even_if_the_session_was_renewed()
    {
        var clock = new AdjustableClock();
        await using var clockApp = app.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<TimeProvider>(clock)));
        var email = await app.CreateUserAsync();
        var browser = IdentityApp.OpenBrowser(clockApp);
        var signedInAt = clock.GetUtcNow();
        await browser.SignInAsync(email);

        // Past half of its 14 days, the cookie is renewed.
        clock.Offset = TimeSpan.FromDays(8);
        Assert.NotEmpty((await browser.GetAsync("/")).SessionCookie);

        const string Hour = "3600", Month = "2592000";
        Assert.Contains("code", Query(await browser.GetAsync(AuthorizeUrl(("max_age", Month)))).Keys);
        Assert.Equal("login_required",
            Query(await browser.GetAsync(AuthorizeUrl(("max_age", Hour), ("prompt", "none"))))["error"]);

        // The time in the token is the first sign-in, then the new one.
        var code = Query(await browser.GetAsync(AuthorizeUrl()))["code"]!;
        Assert.InRange(AuthTime((await ExchangeAsync(browser, code!)).Body) - signedInAt.ToUnixTimeSeconds(), 0, 60);
        var tokens = await GetTokensAsync(browser, email, ("max_age", Hour));
        Assert.InRange(clock.GetUtcNow().ToUnixTimeSeconds() - AuthTime(tokens), 0, 60);
    }

    [Fact]
    public async Task Refreshing_keeps_the_sign_in_time()
    {
        var clock = new AdjustableClock();
        await using var clockApp = app.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<TimeProvider>(clock)));
        var browser = IdentityApp.OpenBrowser(clockApp);
        var tokens = await GetTokensAsync(browser, await app.CreateUserAsync());

        clock.Offset = TimeSpan.FromHours(2);
        var (status, refreshed) = await RefreshAsync(browser, tokens);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(AuthTime(tokens), AuthTime(refreshed));
        Assert.False(AccessToken(refreshed).TryGetClaim("auth_time", out _));
    }

    private static long AuthTime(JsonElement tokens) =>
        new JsonWebToken(tokens.GetProperty("id_token").GetString()).GetPayloadValue<long>("auth_time");

    private sealed class AdjustableClock : TimeProvider
    {
        public TimeSpan Offset { get; set; }

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Offset;
    }

    [Fact]
    public async Task Signing_out_asks_first_then_returns_to_the_app()
    {
        var browser = app.OpenBrowser();
        var tokens = await GetTokensAsync(browser, await app.CreateUserAsync());

        var page = await browser.GetAsync(QueryHelpers.AddQueryString("/connect/logout", new Dictionary<string, string?>
        {
            ["id_token_hint"] = tokens.GetProperty("id_token").GetString(),
            ["post_logout_redirect_uri"] = "com.lunair.app.dev:/signed-out"
        }));
        Assert.DoesNotContain(Browser.LoginPath, (await browser.GetAsync(AuthorizeUrl())).Location);

        var response = await browser.SubmitAsync(page);
        Assert.StartsWith("com.lunair.app.dev:/signed-out", response.Location);
        Assert.Contains(Browser.LoginPath, (await browser.GetAsync(AuthorizeUrl())).Location);
    }

    private static string AuthorizeUrl(params (string Name, string? Value)[] overrides)
    {
        var parameters = new Dictionary<string, string?>
        {
            ["client_id"] = ClientId,
            ["response_type"] = "code",
            ["redirect_uri"] = RedirectUri,
            ["scope"] = "openid profile email offline_access",
            ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier))),
            ["code_challenge_method"] = "S256",
            ["state"] = "xyz"
        };
        foreach (var (name, value) in overrides)
        {
            parameters[name] = value;
        }

        return QueryHelpers.AddQueryString("/connect/authorize", parameters);
    }

    private static async Task<string> GetCodeAsync(
        Browser browser, string email, params (string Name, string? Value)[] overrides)
    {
        var challenge = await browser.GetAsync(AuthorizeUrl(overrides));
        var signedIn = await browser.SignInAsync(email, loginUrl: challenge.Location!);
        var response = await browser.GetAsync(signedIn.Location!);

        Assert.StartsWith(RedirectUri + "?", response.Location);
        Assert.Equal("xyz", Query(response)["state"]);
        return Query(response)["code"]!;
    }

    private static async Task<JsonElement> GetTokensAsync(
        Browser browser, string email, params (string Name, string? Value)[] overrides)
    {
        var (status, body) = await ExchangeAsync(browser, await GetCodeAsync(browser, email, overrides),
            clientId: overrides.FirstOrDefault(o => o.Name == "client_id").Value ?? ClientId);
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }

    private static Task<(HttpStatusCode Status, JsonElement Body)> ExchangeAsync(
        Browser browser, string code, string verifier = Verifier, string clientId = ClientId) => PostTokenAsync(browser, new()
    {
        ["grant_type"] = "authorization_code",
        ["code"] = code,
        ["redirect_uri"] = RedirectUri,
        ["code_verifier"] = verifier,
        ["client_id"] = clientId
    });

    private static Task<(HttpStatusCode Status, JsonElement Body)> RefreshAsync(
        Browser browser, JsonElement tokens, string clientId = ClientId) =>
        PostTokenAsync(browser, new()
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = tokens.GetProperty("refresh_token").GetString()!,
            ["client_id"] = clientId
        });

    private static async Task<(HttpStatusCode Status, JsonElement Body)> PostTokenAsync(
        Browser browser, Dictionary<string, string> parameters)
    {
        return await ReadJsonAsync(await browser.Client.PostAsync(
            "/connect/token", new FormUrlEncodedContent(parameters), TestContext.Current.CancellationToken));
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> GetUserInfoAsync(Browser browser, JsonElement tokens)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/connect/userinfo");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GetProperty("access_token").GetString());
        return await ReadJsonAsync(await browser.Client.SendAsync(request, TestContext.Current.CancellationToken));
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> ReadJsonAsync(HttpResponseMessage response) =>
        (response.StatusCode,
            JsonElement.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)));

    private static Dictionary<string, Microsoft.Extensions.Primitives.StringValues> Query(PageResponse response) =>
        QueryHelpers.ParseQuery(response.Location![response.Location!.IndexOf('?')..]);
}
