using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Lunair.Identity.Areas.Admin.Pages;

public abstract class AdminPageModel : PageModel
{
    /// <summary>Shown once, on the next page. See Shared/_Message.cshtml.</summary>
    protected void ShowMessage(string title, string? text = null, bool isProblem = false)
    {
        TempData["MessageTitle"] = title;
        TempData["MessageText"] = text;
        TempData["MessageIsProblem"] = isProblem;
    }
}
