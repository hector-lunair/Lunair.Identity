using Lunair.Identity.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OpenIddict.Server.AspNetCore;

namespace Lunair.Identity.Pages.Connect;

public class LogoutModel(SignInManager<ApplicationUser> signInManager) : PageModel
{
    public IEnumerable<KeyValuePair<string, string?>> Parameters =>
        Request.Query.SelectMany(p => p.Value, (p, value) => KeyValuePair.Create(p.Key, value));

    // Asks first, so another site can't silently sign the user out.
    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        await signInManager.SignOutAsync();

        // OpenIddict redirects to post_logout_redirect_uri, or to "/" if there is none.
        return SignOut(
            new AuthenticationProperties { RedirectUri = "/" },
            OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }
}
