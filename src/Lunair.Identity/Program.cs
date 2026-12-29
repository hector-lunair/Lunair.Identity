using System.Security.Cryptography.X509Certificates;
using Lunair.Identity.Administration;
using Lunair.Identity.Areas.Identity;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Server;
using Quartz;
using static OpenIddict.Abstractions.OpenIddictConstants;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");

builder.Services.AddDbContext<ApplicationDbContext>(options =>
{
    options.UseNpgsql(connectionString);
    options.UseOpenIddict();
});
builder.Services.AddDatabaseDeveloperPageExceptionFilter();

builder.Services.AddDefaultIdentity<ApplicationUser>(options => options.SignIn.RequireConfirmedAccount = true)
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<ApplicationDbContext>();
builder.Services.ConfigureApplicationCookie(options => options.Events.OnSigningIn = SignInTime.RecordAsync);

// Keep the keys that protect cookies and form tokens in the database: containers lose their files
// when replaced, and every instance must use the same keys. Renaming the app signs everyone out.
builder.Services.AddDataProtection()
    .SetApplicationName("Lunair.Identity")
    .PersistKeysToDbContext<ApplicationDbContext>();

builder.Services.AddControllers();
builder.Services.AddRazorPages(options => options.Conventions.AddAreaFolderApplicationModelConvention(
    "Identity", "/Account/Manage", page => page.Filters.Add(new TypeFilterAttribute<AccountSettingsSessionFilter>())));
builder.Services.AddAdminArea();

// Runs OpenIddict's periodic cleanup of expired tokens and authorizations.
builder.Services.AddQuartz();
builder.Services.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

builder.Services.AddOpenIddict()
    .AddCore(options =>
    {
        options.UseEntityFrameworkCore().UseDbContext<ApplicationDbContext>();
        options.UseQuartz();
    })
    .AddServer(options =>
    {
        options.SetAuthorizationEndpointUris("connect/authorize")
               .SetEndSessionEndpointUris("connect/logout")
               .SetTokenEndpointUris("connect/token")
               .SetUserInfoEndpointUris("connect/userinfo");

        // PKCE is required by each client's own settings, not here, because the OpenID conformance
        // tests use clients without it. Every real client must have the PKCE requirement.
        options.AllowAuthorizationCodeFlow()
               .AllowRefreshTokenFlow();

        // Only accept S256: the "plain" PKCE method offers no protection if the request leaks.
        options.Configure(server => server.CodeChallengeMethods.Remove(CodeChallengeMethods.Plain));

        // AuthorizationController refuses the "request" parameter instead. OpenIddict does it before it checks
        // the redirect address, so it shows the error to the user and the app never receives it.
        options.RemoveEventHandler(OpenIddictServerHandlers.Authentication.ValidateRequestParameter.Descriptor);

        options.RegisterScopes(Scopes.Email, Scopes.Profile, Scopes.Roles);

        // Issue access tokens as plain signed JWTs, so the APIs can validate them with the
        // standard JwtBearer handler and don't need a copy of the encryption key.
        options.DisableAccessTokenEncryption();

        if (builder.Environment.IsDevelopment())
        {
            options.AddDevelopmentEncryptionCertificate()
                   .AddDevelopmentSigningCertificate();
        }
        else
        {
            // The issuer is embedded in every token: changing it later invalidates them.
            options.SetIssuer(new Uri(GetRequiredSetting("OpenIddict:Issuer")));
            options.AddEncryptionCertificate(LoadCertificate("OpenIddict:EncryptionCertificate"))
                   .AddSigningCertificate(LoadCertificate("OpenIddict:SigningCertificate"));
        }

        options.UseAspNetCore()
               .EnableAuthorizationEndpointPassthrough()
               .EnableEndSessionEndpointPassthrough()
               .EnableTokenEndpointPassthrough()
               .EnableUserInfoEndpointPassthrough();
    });

var isGrantAdminCommand = args is [GrantAdminCommand.Name, ..];
if (isGrantAdminCommand)
{
    builder.Logging.ClearProviders(); // Database logs would bury the command's answer.
}

var app = builder.Build();

if (isGrantAdminCommand)
{
    Environment.ExitCode = await GrantAdminCommand.RunAsync(app.Services, args, Console.Out);
    return;
}

if (app.Environment.IsDevelopment())
{
    app.UseMigrationsEndPoint();
    await DevelopmentSeeder.SeedAsync(app.Services);
    if (app.Configuration.GetValue<bool>(ConformanceSeeder.EnabledSetting))
    {
        await ConformanceSeeder.SeedAsync(app.Services);
    }
}
else
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();

app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();
app.MapControllers();
app.MapRazorPages()
   .WithStaticAssets();

await app.RunAsync();

string GetRequiredSetting(string key) =>
    builder.Configuration[key] is { Length: > 0 } value
        ? value
        : throw new InvalidOperationException($"Setting '{key}' is required outside Development.");

// Expects a base64-encoded PFX without a password, which is what an App Service
// Key Vault reference to a certificate's secret resolves to.
X509Certificate2 LoadCertificate(string key) =>
    X509CertificateLoader.LoadPkcs12(Convert.FromBase64String(GetRequiredSetting(key)), password: null);
