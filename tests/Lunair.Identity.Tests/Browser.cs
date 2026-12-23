using System.Net;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;

namespace Lunair.Identity.Tests;

/// <summary>An HTTP client with its own cookies that submits forms the way a browser does.</summary>
public sealed class Browser(HttpClient client)
{
    public const string LoginPath = "/Identity/Account/Login";

    public HttpClient Client => client;

    public async Task<PageResponse> GetAsync(string url) =>
        await PageResponse.ReadAsync(await client.GetAsync(url, TestContext.Current.CancellationToken));

    /// <summary>Submits the page's form, including its hidden fields, with the given values filled in.</summary>
    public async Task<PageResponse> SubmitAsync(PageResponse page, params (string Name, string Value)[] values)
    {
        var form = page.Document.QuerySelector<IHtmlFormElement>("main form[method=post]")!; // Skips the header's sign-out form.
        var fields = form.QuerySelectorAll<IHtmlInputElement>("input[name]")
            .Where(input => input.Type != "checkbox" || input.IsChecked)
            .ToDictionary(input => input.Name!, input => input.Value);
        foreach (var (name, value) in values)
        {
            fields[name] = value;
        }

        // A form without an action posts back to the page it is on.
        var action = form.GetAttribute("action") is { Length: > 0 } target ? target : page.Url;
        return await PageResponse.ReadAsync(await client.PostAsync(
            action, new FormUrlEncodedContent(fields), TestContext.Current.CancellationToken));
    }

    public async Task<PageResponse> EnterEmailAsync(string email, string loginUrl = LoginPath) =>
        await SubmitAsync(await GetAsync(loginUrl), ("Email", email));

    public async Task<PageResponse> SignInAsync(
        string email, string password = IdentityApp.Password, string loginUrl = LoginPath, bool rememberMe = false)
    {
        var page = await EnterEmailAsync(email, loginUrl);
        return await SubmitAsync(page, rememberMe
            ? [("Password", password), ("RememberMe", "true")]
            : [("Password", password)]);
    }
}

public sealed record PageResponse(
    HttpStatusCode Status, string Url, string? Location, string Body, IHtmlDocument Document, string[] Cookies)
{
    /// <summary>The error message shown on a sign-in page.</summary>
    public string? Problem => Document.QuerySelector("#problem")?.TextContent;

    public string? Lead => Document.QuerySelector(".lead")?.TextContent;

    public static async Task<PageResponse> ReadAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return new PageResponse(
            response.StatusCode,
            response.RequestMessage!.RequestUri!.PathAndQuery,
            response.Headers.Location?.OriginalString,
            body,
            new HtmlParser().ParseDocument(body),
            response.Headers.TryGetValues("Set-Cookie", out var cookies) ? [.. cookies] : []);
    }
}
