using System.Net;

namespace Lunair.Identity.Tests;

public class SignInTests(IdentityApp app)
{
    private const string WrongPassword = "That email and password don’t match. Try again.";

    [Fact]
    public async Task Correct_password_signs_in()
    {
        var response = await app.OpenBrowser().SignInAsync(await app.CreateUserAsync());

        Assert.Equal(HttpStatusCode.Redirect, response.Status);
        Assert.Equal("/", response.Location);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Session_outlives_the_browser_only_if_asked(bool rememberMe)
    {
        var response = await app.OpenBrowser().SignInAsync(await app.CreateUserAsync(), rememberMe: rememberMe);

        var cookie = Assert.Single(response.Cookies, c => c.StartsWith(".AspNetCore.Identity.Application="));
        Assert.Equal(rememberMe, cookie.Contains("expires=", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("/Privacy", "/Privacy")]
    [InlineData("https://evil.example/", "/")]
    [InlineData("//evil.example/", "/")]
    public async Task Only_returns_to_local_urls(string returnUrl, string expected)
    {
        var response = await app.OpenBrowser().SignInAsync(
            await app.CreateUserAsync(), loginUrl: LoginUrl(returnUrl));

        Assert.Equal(expected, response.Location);
    }

    [Theory]
    [InlineData("/connect/authorize?client_id=lunair-mobile-dev", "to continue to Lunair mobile (development)")]
    [InlineData("/connect/authorize?client_id=unknown", "with your Lunair account")]
    [InlineData("/connect/authorize", "with your Lunair account")]
    [InlineData("https://evil.example/?client_id=lunair-mobile-dev", "with your Lunair account")]
    public async Task Shows_which_app_asked_for_the_sign_in(string returnUrl, string expected)
    {
        var page = await app.OpenBrowser().GetAsync(LoginUrl(returnUrl));

        Assert.Equal(expected, page.Lead);
    }

    [Theory]
    [InlineData("")]
    [InlineData("nope")]
    public async Task Invalid_email_is_explained(string email)
    {
        var page = await app.OpenBrowser().EnterEmailAsync(email);

        Assert.Equal("Enter an email address, like name@example.com.", page.Problem);
    }

    [Fact]
    public async Task Email_step_does_not_reveal_who_has_an_account()
    {
        var known = await app.OpenBrowser().EnterEmailAsync(await app.CreateUserAsync());
        var unknown = await app.OpenBrowser().EnterEmailAsync("nobody@example.com");

        Assert.Equal(known.Document.QuerySelector("h1")!.TextContent, unknown.Document.QuerySelector("h1")!.TextContent);
        Assert.Null(known.Problem);
        Assert.Null(unknown.Problem);
    }

    [Fact]
    public async Task Email_stays_out_of_the_url()
    {
        var email = await app.CreateUserAsync();
        var page = await app.OpenBrowser().EnterEmailAsync(email);

        Assert.DoesNotContain(email, page.Url);
        Assert.DoesNotContain(email, page.Document.QuerySelector("form")!.GetAttribute("action"));
    }

    [Fact]
    public async Task Password_step_without_an_email_starts_over()
    {
        var browser = app.OpenBrowser();
        var page = await browser.EnterEmailAsync("someone@example.com");
        var response = await browser.SubmitAsync(page, ("Email", ""), ("Password", IdentityApp.Password));

        Assert.Equal(Browser.LoginPath, response.Location);
    }

    [Fact]
    public async Task Empty_password_is_explained()
    {
        var response = await app.OpenBrowser().SignInAsync(await app.CreateUserAsync(), "");

        Assert.Equal("Enter your password.", response.Problem);
    }

    [Fact]
    public async Task Wrong_password_and_unknown_account_look_the_same()
    {
        var wrong = await app.OpenBrowser().SignInAsync(await app.CreateUserAsync(), "wrong-password");
        var unknown = await app.OpenBrowser().SignInAsync("nobody@example.com", "wrong-password");

        Assert.Equal(WrongPassword, wrong.Problem);
        Assert.Equal(WrongPassword, unknown.Problem);
        Assert.DoesNotContain("wrong-password", wrong.Body);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Fifth_wrong_password_locks_the_account(bool confirmed)
    {
        var email = await app.CreateUserAsync(confirmed);
        var browser = app.OpenBrowser();
        for (var attempt = 1; attempt <= 4; attempt++)
        {
            Assert.Equal(WrongPassword, (await browser.SignInAsync(email, "wrong-password")).Problem);
        }

        Assert.EndsWith("/Lockout", (await browser.SignInAsync(email, "wrong-password")).Location);

        var correct = await browser.SignInAsync(email);
        Assert.EndsWith("/Lockout", correct.Location);
        Assert.Contains("paused for 5 minutes", (await browser.GetAsync(correct.Location!)).Lead);
    }

    [Fact]
    public async Task Unconfirmed_account_is_only_revealed_to_its_owner()
    {
        var email = await app.CreateUserAsync(confirmed: false);

        var wrong = await app.OpenBrowser().SignInAsync(email, "wrong-password");
        var correct = await app.OpenBrowser().SignInAsync(email);

        Assert.Equal(WrongPassword, wrong.Problem);
        Assert.Equal("Confirm your email address before you sign in.", correct.Problem);
        Assert.NotNull(correct.Document.QuerySelector("a[href*=ResendEmailConfirmation]"));
    }

    private static string LoginUrl(string returnUrl) =>
        $"{Browser.LoginPath}?ReturnUrl={Uri.EscapeDataString(returnUrl)}";
}
