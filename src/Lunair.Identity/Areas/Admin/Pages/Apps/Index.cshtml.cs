using Lunair.Identity.Administration;

namespace Lunair.Identity.Areas.Admin.Pages.Apps;

public class IndexModel(ClientAppAdministration administration, ScopeAdministration scopes) : AdminPageModel
{
    private List<ScopeOption> options = [];

    public IReadOnlyList<ClientApp> Apps { get; private set; } = [];

    public string DescribeScopes(ClientApp app) =>
        string.Join(", ", options.Select(scope => scope.Value).Where(app.Allows)) is { Length: > 0 } allowed ? allowed : "None";

    public async Task OnGetAsync()
    {
        Apps = await administration.ListAsync();
        options = await scopes.ListOptionsAsync();
    }
}
