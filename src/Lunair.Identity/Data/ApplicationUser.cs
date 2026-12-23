using Microsoft.AspNetCore.Identity;

namespace Lunair.Identity.Data;

// Add profile properties here, then create a migration.
public class ApplicationUser : IdentityUser
{
    public DateTimeOffset? LastSignInAt { get; set; }
}
