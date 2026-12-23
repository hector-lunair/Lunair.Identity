using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Lunair.Identity.Tests;

/// <summary>Uses the server the way the mobile app does: authorization code with PKCE, then refresh tokens.</summary>
public class OpenIdConnectTests(IdentityApp app)
{
    private const string ClientId = "lunair-mobile-dev";
    private const string RedirectUri = "com.lunair.app.dev:/callback";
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
        var response = await app.OpenBrowser().GetAsync(QueryHelpers.AddQueryString("/connect/authorize",
            new Dictionary<string, string?>
            {
                ["client_id"] = ClientId, ["response_type"] = "code", ["redirect_uri"] = RedirectUri, ["scope"] = "openid"
            }));

        Assert.Equal((HttpStatusCode.BadRequest, null), (response.Status, response.Location));
        Assert.Contains("error:invalid_request", response.Body);
        Assert.Contains("code_challenge", response.Body);
    }

    [Fact]
    public async Task Unknown_redirect_uri_is_refused()
    {
        var response = await app.OpenBrowser().GetAsync(AuthorizeUrl(("redirect_uri", "com.evil:/callback")));

        Assert.Equal(HttpStatusCode.BadRequest, response.Status);
        Assert.Null(response.Location);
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

    private static string AuthorizeUrl(params (string Name, string Value)[] overrides)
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
        Browser browser, string email, params (string Name, string Value)[] overrides)
    {
        var challenge = await browser.GetAsync(AuthorizeUrl(overrides));
        var signedIn = await browser.SignInAsync(email, loginUrl: challenge.Location!);
        var response = await browser.GetAsync(signedIn.Location!);

        Assert.StartsWith(RedirectUri + "?", response.Location);
        Assert.Equal("xyz", Query(response)["state"]);
        return Query(response)["code"]!;
    }

    private static async Task<JsonElement> GetTokensAsync(
        Browser browser, string email, params (string Name, string Value)[] overrides)
    {
        var (status, body) = await ExchangeAsync(browser, await GetCodeAsync(browser, email, overrides));
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }

    private static Task<(HttpStatusCode Status, JsonElement Body)> ExchangeAsync(
        Browser browser, string code, string verifier = Verifier) => PostTokenAsync(browser, new()
    {
        ["grant_type"] = "authorization_code",
        ["code"] = code,
        ["redirect_uri"] = RedirectUri,
        ["code_verifier"] = verifier
    });

    private static Task<(HttpStatusCode Status, JsonElement Body)> RefreshAsync(Browser browser, JsonElement tokens) =>
        PostTokenAsync(browser, new()
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = tokens.GetProperty("refresh_token").GetString()!
        });

    private static async Task<(HttpStatusCode Status, JsonElement Body)> PostTokenAsync(
        Browser browser, Dictionary<string, string> parameters)
    {
        parameters["client_id"] = ClientId;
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
