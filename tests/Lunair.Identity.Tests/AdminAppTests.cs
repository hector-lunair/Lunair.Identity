using System.Net;
using System.Security.Claims;
using Lunair.Identity.Administration;
using Lunair.Identity.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Lunair.Identity.Tests;

public class AdminAppTests(IdentityApp app)
{
    private const string AppsPath = "/Admin/Apps";
    private const string ScopesPath = "/Admin/Scopes";

    [Fact]
    public async Task Client_app_can_be_added_changed_and_deleted()
    {
        var id = NewName("app");
        var (browser, admin, _) = await app.SignInAdministratorAsync();

        var response = await browser.SubmitAsync(await browser.GetAsync($"{AppsPath}/Edit"),
            ("name", $" {id} name "), ("clientId", id), ("redirectAddresses", "com.example.app:/callback\r\nhttps://example.com/callback\r\n"),
            ("scopes", "email"), ("scopes", "offline_access"), ("scopes", "deleted.meanwhile"));
        var list = await browser.GetAsync(response.Location!);
        Assert.Equal($"{id} name was added", list.Message);
        var row = Row(list, id);
        Assert.Contains("com.example.app:/callback", row);
        Assert.Contains("email, offline_access", row);
        Assert.DoesNotContain("deleted.meanwhile", row);

        // The form shows what was saved, and the client ID can't be changed even by a forged form.
        var edit = await browser.GetAsync(LinkTo(list, $"{id} name"));
        Assert.Equal(["email", "offline_access"], edit.Document.QuerySelectorAll("input[name=scopes][checked]").Select(i => i.GetAttribute("value")));
        await browser.SubmitAsync(edit, ("name", id), ("clientId", "forged"),
            ("redirectAddresses", "https://example.com/callback"), ("postLogoutAddresses", "https://example.com/bye"), ("scopes", "email"));
        list = await browser.GetAsync(AppsPath);
        Assert.DoesNotContain("com.example.app:/callback", Row(list, id));

        // Saving without changes logs nothing.
        edit = await browser.GetAsync(LinkTo(list, id));
        await browser.SubmitAsync(edit);

        var delete = await browser.GetAsync(edit.Url.Replace("/Edit/", "/Delete/"));
        Assert.Contains("doesn’t match", (await browser.SubmitAsync(delete, ("confirmation", "other"))).Problem);
        await browser.SubmitAsync(delete, ("confirmation", id));
        Assert.DoesNotContain(id, (await browser.GetAsync(AppsPath)).Document.QuerySelector("table")!.TextContent);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(edit.Url)).Status);

        var entries = (await app.ReadActivityAsync($"{id} name")).Concat(await app.ReadActivityAsync(id)).ToList();
        Assert.Equal([ActivityAction.AppAdded, ActivityAction.AppChanged, ActivityAction.AppDeleted], entries.Select(e => e.Action));
        Assert.All(entries, e => Assert.Equal(admin, e.ActorName));
        Assert.Equal($"Name was {id} name. Redirect addresses: removed com.example.app:/callback. "
            + "Post-logout addresses: added https://example.com/bye. Scopes: removed offline_access.", entries[1].Details);
    }

    [Fact]
    public async Task Problems_are_listed_and_nothing_typed_is_lost()
    {
        var (browser, _, _) = await app.SignInAdministratorAsync();
        var page = await browser.GetAsync($"{AppsPath}/Edit");

        var response = await browser.SubmitAsync(page, ("name", " "), ("clientId", "lunair-mobile-dev"),
            ("redirectAddresses", "http://portal.example.com/callback"), ("scopes", "email"));

        Assert.Equal(["#name", "#clientId", "#redirectAddresses"],
            response.Document.QuerySelectorAll(".msg.bad a").Select(link => link.GetAttribute("href")));
        Assert.Contains("Fix 3 fields", response.Message);
        Assert.Contains("already belongs to another app", ProblemWith(response, "clientId"));
        Assert.Equal("http://portal.example.com/callback", response.Document.QuerySelector("textarea")!.TextContent);
        Assert.NotNull(response.Document.QuerySelector("input[value=email][checked]"));
    }

    [Theory]
    [InlineData("https://example.com/callback", true)]
    [InlineData("com.example.app:/callback", true)]
    [InlineData("http://localhost:3000/callback", true)] // Only in Development: see below.
    [InlineData("http://example.com/callback", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("data:text/html,x", false)]
    [InlineData("myapp:/callback", false)]
    [InlineData("ftp://localhost/callback", false)]
    [InlineData("https://example.com/#token", false)]
    [InlineData("https://lunair.mx@example.com/", false)]
    [InlineData("/callback", false)]
    [InlineData("https://example.com/a b", false)]
    public async Task Redirect_addresses_must_lead_to_the_app(string address, bool isValid)
    {
        var (browser, _, _) = await app.SignInAdministratorAsync();

        var response = await browser.SubmitAsync(await browser.GetAsync($"{AppsPath}/Edit"),
            ("name", "Addresses"), ("clientId", NewName("app")), ("redirectAddresses", $"https://ok.example.com/\n{address}"));

        Assert.Equal(isValid, response.Location is not null);
        Assert.Equal(isValid, ProblemWith(response, "redirectAddresses") is null);
    }

    [Theory]
    [InlineData("http://localhost:3000/callback")]
    [InlineData("https://127.0.0.1/callback")]
    public async Task Local_addresses_are_refused_in_production(string address)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var administration = ActivatorUtilities.CreateInstance<ClientAppAdministration>(scope.ServiceProvider, new Production());

        var problems = await administration.CreateAsync(new ClaimsPrincipal(),
            new ClientAppForm { Name = "Local", ClientId = NewName("app"), RedirectAddresses = address });

        Assert.Equal("redirectAddresses", Assert.Single(problems).Field);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Has-Capitals")]
    [InlineData("has space")]
    [InlineData("-hyphen-first")]
    public async Task Client_id_format_is_checked(string clientId)
    {
        var (browser, _, _) = await app.SignInAdministratorAsync();

        var response = await browser.SubmitAsync(await browser.GetAsync($"{AppsPath}/Edit"),
            ("name", "Format"), ("clientId", clientId), ("redirectAddresses", "https://example.com/"));

        Assert.Contains("lowercase letters", ProblemWith(response, "clientId"));
    }

    [Fact]
    public async Task Scope_can_be_added_changed_and_deleted()
    {
        var value = NewName("scope") + ".read";
        var (browser, admin, _) = await app.SignInAdministratorAsync();

        var response = await browser.SubmitAsync(await browser.GetAsync($"{ScopesPath}/Edit"),
            ("name", value + " name"), ("value", value), ("description", "Reads things"), ("apis", "orders-api\r\nstock-api"));
        var list = await browser.GetAsync(response.Location!);
        Assert.StartsWith($"{value} name was added", list.Message);
        Assert.Contains("0 client apps", Row(list, value));

        var clientId = await app.CreateClientAppAsync(value);
        Assert.Contains("1 client app", Row(await browser.GetAsync(ScopesPath), value));

        var edit = await browser.GetAsync(LinkTo(list, value + " name"));
        await browser.SubmitAsync(edit, ("value", "forged"), ("apis", "orders-api"));
        await browser.SubmitAsync(await browser.GetAsync(edit.Url));

        var delete = await browser.GetAsync(edit.Url.Replace("/Edit/", "/Delete/"));
        Assert.Contains($"{clientId} will lose access to orders-api", delete.Body);
        await browser.SubmitAsync(delete);
        Assert.DoesNotContain(value, Row(await browser.GetAsync(AppsPath), clientId));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(edit.Url)).Status);

        var entries = await app.ReadActivityAsync(value);
        Assert.Equal(
            [
                (admin, ActivityAction.ScopeCreated, "APIs: added orders-api, stock-api."),
                (admin, ActivityAction.ScopeChanged, "APIs: removed stock-api."),
                (admin, ActivityAction.ScopeDeleted, $"Client apps: removed {clientId}.")
            ],
            entries.Select(e => (e.ActorName, e.Action, e.Details)));

        var log = await browser.GetAsync($"/Admin/Activity?what=AppChanges&who={value}");
        Assert.Equal(3, log.Document.QuerySelectorAll($"td a[href='{ScopesPath}']").Length);
    }

    [Theory]
    [InlineData("", "orders", "api", "name")]
    [InlineData("Orders", "Orders Read", "api", "value")]
    [InlineData("Orders", "email", "api", "value")]
    [InlineData("Orders", "openid", "api", "value")]
    [InlineData("Orders", "orders", " ", "apis")]
    [InlineData("Orders", "orders", "two words", "apis")]
    public async Task Invalid_scopes_are_explained(string name, string value, string apis, string field)
    {
        var (browser, _, _) = await app.SignInAdministratorAsync();

        var response = await browser.SubmitAsync(await browser.GetAsync($"{ScopesPath}/Edit"),
            ("name", name), ("value", value), ("apis", apis));

        Assert.NotNull(ProblemWith(response, field));
        Assert.Contains("Fix 1 field.", response.Message);
    }

    [Theory]
    [InlineData($"{AppsPath}/Edit/missing")]
    [InlineData($"{AppsPath}/Delete/missing")]
    [InlineData($"{ScopesPath}/Edit/missing")]
    [InlineData($"{ScopesPath}/Delete/missing")]
    public async Task Unknown_apps_and_scopes_are_not_found(string path)
    {
        var (browser, _, _) = await app.SignInAdministratorAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(path)).Status);
    }

    private static string NewName(string prefix) => $"{prefix}-{Guid.NewGuid():N}";

    private static string Row(PageResponse list, string text) =>
        list.Document.QuerySelectorAll("tbody tr").Single(row => row.TextContent.Contains(text)).TextContent;

    private static string LinkTo(PageResponse list, string name) =>
        list.Document.QuerySelectorAll("tbody th a").Single(link => link.TextContent == name).GetAttribute("href")!;

    private static string? ProblemWith(PageResponse page, string field) =>
        page.Document.QuerySelector($"#{field}-problem")?.TextContent;

    private sealed class Production : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
