using Lunair.Identity.Administration;

namespace Lunair.Identity.Areas.Admin.Pages.Scopes;

public class IndexModel(ScopeAdministration administration, ClientAppAdministration apps) : AdminPageModel
{
    public sealed record Row(ApiScope Scope, int Apps);

    public IReadOnlyList<Row> Scopes { get; private set; } = [];

    public async Task OnGetAsync()
    {
        var allApps = await apps.ListAsync();
        Scopes = [.. (await administration.ListAsync()).Select(scope => new Row(scope, allApps.Count(app => app.Allows(scope.Value))))];
    }
}
