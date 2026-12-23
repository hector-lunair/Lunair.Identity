using System.Net;
using Lunair.Identity.Administration;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Lunair.Identity.Tests;

public class AdminRoleTests(IdentityApp app)
{
    private const string RolesPath = "/Admin/Roles";

    [Fact]
    public async Task Role_can_be_created_renamed_and_deleted()
    {
        var name = $"Role {Guid.NewGuid():N}";
        var (browser, admin, _) = await app.SignInAdministratorAsync();

        var response = await browser.SubmitAsync(await browser.GetAsync(RolesPath), ("name", $"  {name} "));
        Assert.Equal($"{name} was created", (await browser.GetAsync(response.Location!)).Message);

        var email = await app.CreateUserAsync();
        await app.WithUsersAsync(async users => await users.AddToRoleAsync((await users.FindByEmailAsync(email))!, name));
        var id = await GetRoleIdAsync(name);

        var rename = await browser.GetAsync($"{RolesPath}/Rename/{id}");
        Assert.Contains("1 user has this role", rename.Body);
        response = await browser.SubmitAsync(rename, ("name", name + " 2"));
        Assert.Equal($"{name} is now called {name} 2", (await browser.GetAsync(response.Location!)).Message);

        var delete = await browser.GetAsync($"{RolesPath}/Delete/{id}");
        Assert.Contains("1 user will lose this role", delete.Body);
        await browser.SubmitAsync(delete);
        Assert.Null(await GetRoleIdAsync(name + " 2"));
        Assert.Empty(await app.WithUsersAsync(async users => await users.GetRolesAsync((await users.FindByEmailAsync(email))!)));

        await using var scope = app.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().ActivityEntries
            .Where(e => e.TargetId == id).OrderBy(e => e.Id).ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal([ActivityAction.RoleCreated, ActivityAction.RoleRenamed, ActivityAction.RoleDeleted], entries.Select(e => e.Action));
        Assert.All(entries, e => Assert.Equal(admin, e.ActorName));
    }

    [Fact]
    public async Task Invalid_names_are_explained()
    {
        var existing = await app.CreateRoleAsync();
        var (browser, _, _) = await app.SignInAdministratorAsync();
        var page = await browser.GetAsync(RolesPath);

        Assert.Equal("Enter a name for the role.", (await browser.SubmitAsync(page, ("name", " "))).Problem);
        Assert.Equal("Use at most 256 characters.", (await browser.SubmitAsync(page, ("name", new string('x', 257)))).Problem);
        Assert.Equal($"There’s already a role called “{existing}”.",
            (await browser.SubmitAsync(page, ("name", existing.ToUpperInvariant()))).Problem);

        var other = await app.CreateRoleAsync();
        var rename = await browser.GetAsync($"{RolesPath}/Rename/{await GetRoleIdAsync(other)}");
        Assert.Contains("already a role called", (await browser.SubmitAsync(rename, ("name", existing))).Problem);
    }

    [Theory]
    [InlineData("Rename")]
    [InlineData("Delete")]
    public async Task Administrator_role_cannot_be_changed(string action)
    {
        var (browser, _, _) = await app.SignInAdministratorAsync();
        var path = $"{RolesPath}/{action}/{await GetRoleIdAsync(AdminArea.Role)}";
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(path)).Status);

        // Posting directly, without the page, is refused too.
        var token = (await browser.GetAsync(RolesPath)).Document.QuerySelector("input[name=__RequestVerificationToken]")!.GetAttribute("value")!;
        var response = await browser.Client.PostAsync(path,
            new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), KeyValuePair.Create("name", "x")]),
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task<string?> GetRoleIdAsync(string name)
    {
        await using var scope = app.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>().FindByNameAsync(name))?.Id;
    }
}
