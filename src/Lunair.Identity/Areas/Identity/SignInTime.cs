using System.Globalization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Lunair.Identity.Areas.Identity;

/// <summary>
/// Remembers when the user really signed in. The cookie's own issue date can't tell,
/// because it changes each time the cookie is renewed.
/// </summary>
public static class SignInTime
{
    private const string Key = "SignedInAt";

    /// <summary>
    /// A new sign-in has no time yet. Renewing the session keeps its properties, and so the original time.
    /// </summary>
    public static Task RecordAsync(CookieSigningInContext context)
    {
        context.Properties.Items.TryAdd(Key,
            context.Options.TimeProvider!.GetUtcNow().ToString("O", CultureInfo.InvariantCulture));
        return Task.CompletedTask;
    }

    /// <returns>Null for sessions that started before this time was recorded.</returns>
    public static DateTimeOffset? GetSignInTime(this AuthenticationProperties properties) =>
        DateTimeOffset.TryParseExact(properties.GetString(Key), "O", CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var time) ? time : null;
}
