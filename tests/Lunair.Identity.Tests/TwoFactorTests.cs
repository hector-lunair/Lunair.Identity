using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;

namespace Lunair.Identity.Tests;

public class TwoFactorTests(IdentityApp app)
{
    private const string LoginUrl = Browser.LoginPath + "?ReturnUrl=%2FPrivacy";

    [Fact]
    public async Task Authenticator_code_signs_in()
    {
        var (browser, page, key, _) = await PassPasswordStepAsync();
        var code = CreateCode(key);

        // People often type the code in two groups, the way authenticator apps show it.
        var response = await browser.SubmitAsync(page, ("Code", $"{code[..3]} {code[3..]}"));

        Assert.Equal(HttpStatusCode.Redirect, response.Status);
        Assert.Equal("/Privacy", response.Location);
    }

    [Theory]
    [InlineData("")]
    [InlineData("12")]
    [InlineData("abcdef")]
    public async Task Incomplete_code_is_explained(string code)
    {
        var (browser, page, _, _) = await PassPasswordStepAsync();

        Assert.Equal("Enter all 6 digits.", (await browser.SubmitAsync(page, ("Code", code))).Problem);
    }

    [Fact]
    public async Task Fifth_wrong_code_locks_the_account()
    {
        var (browser, page, key, _) = await PassPasswordStepAsync();
        var wrongCode = CreateWrongCode(key);
        for (var attempt = 1; attempt <= 4; attempt++)
        {
            Assert.Equal(
                "That code isn’t right. Try the newest one in your app.",
                (await browser.SubmitAsync(page, ("Code", wrongCode))).Problem);
        }

        Assert.EndsWith("/Lockout", (await browser.SubmitAsync(page, ("Code", wrongCode))).Location);
    }

    [Fact]
    public async Task Recovery_code_works_once()
    {
        var email = await app.CreateUserAsync();
        var (_, recoveryCodes) = await app.EnableTwoFactorAsync(email);

        Assert.Equal("/Privacy", (await UseRecoveryCodeAsync()).Location);
        Assert.Equal("That recovery code isn’t right, or it was already used.", (await UseRecoveryCodeAsync()).Problem);

        async Task<PageResponse> UseRecoveryCodeAsync()
        {
            var browser = app.OpenBrowser();
            var page = await browser.GetAsync((await browser.SignInAsync(email, loginUrl: LoginUrl)).Location!);
            return await browser.SubmitAsync(await OpenRecoveryPageAsync(browser, page), ("Code", recoveryCodes[0]));
        }
    }

    [Fact]
    public async Task Empty_recovery_code_is_explained()
    {
        var (browser, page, _, _) = await PassPasswordStepAsync();
        var response = await browser.SubmitAsync(await OpenRecoveryPageAsync(browser, page), ("Code", " "));

        Assert.Equal("Enter one of your recovery codes.", response.Problem);
    }

    [Theory]
    [InlineData("/Identity/Account/LoginWith2fa")]
    [InlineData("/Identity/Account/LoginWithRecoveryCode")]
    public async Task Code_pages_need_the_password_step_first(string path)
    {
        var response = await app.OpenBrowser().GetAsync(path);

        Assert.Equal(Browser.LoginPath, response.Location);
    }

    [Fact]
    public async Task Correct_code_without_the_password_step_is_refused()
    {
        var (_, page, key, _) = await PassPasswordStepAsync();

        // A stranger who has a code, and an antiforgery token of their own, but not the password.
        var stranger = app.OpenBrowser();
        var token = (await stranger.GetAsync(Browser.LoginPath)).Document
            .QuerySelector("input[name=__RequestVerificationToken]")!.GetAttribute("value")!;
        var response = await stranger.SubmitAsync(page, ("__RequestVerificationToken", token), ("Code", CreateCode(key)));

        Assert.StartsWith(Browser.LoginPath + "?", response.Location);
    }

    private async Task<(Browser Browser, PageResponse Page, string Key, string[] RecoveryCodes)> PassPasswordStepAsync()
    {
        var email = await app.CreateUserAsync();
        var (key, recoveryCodes) = await app.EnableTwoFactorAsync(email);

        var browser = app.OpenBrowser();
        var response = await browser.SignInAsync(email, loginUrl: LoginUrl);
        Assert.Contains("/LoginWith2fa", response.Location);
        return (browser, await browser.GetAsync(response.Location!), key, recoveryCodes);
    }

    private static Task<PageResponse> OpenRecoveryPageAsync(Browser browser, PageResponse page) =>
        browser.GetAsync(page.Document.QuerySelector("a[href*=LoginWithRecoveryCode]")!.GetAttribute("href")!);

    // Codes for nearby time steps are accepted too, so avoid all of them.
    private static string CreateWrongCode(string key)
    {
        var accepted = Enumerable.Range(-4, 9).Select(offset => CreateCode(key, offset)).ToHashSet();
        return Enumerable.Range(0, 10).Select(i => i.ToString("D6", CultureInfo.InvariantCulture)).First(c => !accepted.Contains(c));
    }

    /// <summary>What an authenticator app shows (RFC 6238).</summary>
    internal static string CreateCode(string base32Key, int stepOffset = 0)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bits = string.Concat(base32Key.Select(c => alphabet.IndexOf(c).ToString("B5", CultureInfo.InvariantCulture)));
        var key = bits.Chunk(8).Where(b => b.Length == 8).Select(b => Convert.ToByte(new string(b), 2)).ToArray();

        var step = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(step, (DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30) + stepOffset);
        var hash = HMACSHA1.HashData(key, step);
        var number = BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(hash[^1] & 0xF)) & int.MaxValue;
        return (number % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }
}
