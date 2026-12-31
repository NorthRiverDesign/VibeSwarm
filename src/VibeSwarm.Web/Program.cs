using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Services;
using VibeSwarm.Web.Endpoints;
using VibeSwarm.Web.Hubs;
using VibeSwarm.Web.Middleware;
using VibeSwarm.Web.Services;
using VibeSwarm.Web.Services.Updates;

// Load environment variables from .env file (if it exists)
// Walk up from the current directory and base directory to find .env at the repo root
static string? FindEnvFile()
{
    var searchRoots = new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory };
    foreach (var root in searchRoots)
    {
        var dir = new DirectoryInfo(root);
        while (dir is not null)
        {
            var envFile = Path.Combine(dir.FullName, ".env");
            if (File.Exists(envFile))
                return envFile;
            dir = dir.Parent;
        }
    }
    return null;
}

var envPath = FindEnvFile();
if (envPath is not null)
{
    Console.WriteLine($"Loading environment variables from: {envPath}");
    DotNetEnv.Env.Load(envPath);
}

// The encryption keys, the database chosen in Settings and the skills are kept here. A new Linux user
// may not have the folder yet, and .NET then answers "" for it: the keys would land in the working
// directory and be lost, with every saved credential, once something else created the folder.
try
{
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
{
    Console.WriteLine($"Couldn't create the user's data folder, so encryption keys are kept in the working directory: {ex.Message}");
}

var builder = WebApplication.CreateBuilder(args);
var runtimeDatabaseConfigurationStore = new DatabaseRuntimeConfigurationStore();
var runtimeDatabaseConfiguration = runtimeDatabaseConfigurationStore.Load();

// Self-signed certificate for HTTPS, generated only when HTTPS is turned on in Settings.
var certPath = HttpsCertificate.GetPath(builder.Configuration, AppContext.BaseDirectory);
var certPassword = HttpsCertificate.Password;

// Configure Kestrel HTTPS defaults with the self-signed certificate.
// Addresses come from ASPNETCORE_URLS and the Serve over HTTPS setting; they are bound after the
// database is migrated (see ServerUrlResolver below). This callback only runs for an https:// address.
builder.WebHost.ConfigureKestrel(serverOptions =>
{
    serverOptions.ConfigureHttpsDefaults(httpsOptions =>
    {
        httpsOptions.ServerCertificate = X509CertificateLoader.LoadPkcs12FromFile(certPath, certPassword);
    });
});

var environmentConnectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Default")
	?? Environment.GetEnvironmentVariable("CONNECTIONSTRINGS__DEFAULT");
var connectionString = environmentConnectionString
	?? runtimeDatabaseConfiguration?.ConnectionString
	?? builder.Configuration.GetConnectionString("Default")
	?? "Data Source=vibeswarm.db";

// Determine database provider: env var > runtime config > config > default (sqlite)
var databaseProvider = Environment.GetEnvironmentVariable("DATABASE_PROVIDER")
	?? runtimeDatabaseConfiguration?.Provider
	?? builder.Configuration["Database:Provider"]
	?? "sqlite";

// Validate that non-SQLite providers have a connection string configured
var resolvedProvider = VibeSwarm.Shared.Data.DataServiceExtensions.ResolveProviderName(databaseProvider);
if (resolvedProvider != "sqlite" && connectionString == "Data Source=vibeswarm.db")
{
    throw new InvalidOperationException(
        $"DATABASE_PROVIDER is set to '{databaseProvider}' but no connection string is configured. " +
        "Set ConnectionStrings__Default as an environment variable or in appsettings.json.");
}

Console.WriteLine($"Database provider: {resolvedProvider}");
if (runtimeDatabaseConfiguration != null)
{
	Console.WriteLine($"Runtime database config: {runtimeDatabaseConfigurationStore.ConfigurationPath}");
}

builder.Services.AddAuthorization();
var dataProtectionDirectory = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "VibeSwarm",
    "DataProtectionKeys");
Directory.CreateDirectory(dataProtectionDirectory);
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionDirectory))
    .SetApplicationName("VibeSwarm");

builder.Services.AddRazorPages();

// Add controllers for API endpoints with JSON serialization config
builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles;
        options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    });
builder.Services.Configure<ApiBehaviorOptions>(options =>
{
	options.InvalidModelStateResponseFactory = context =>
	{
		var validationErrors = context.ModelState
			.Where(entry => entry.Value?.Errors.Count > 0)
			.SelectMany(entry => entry.Value!.Errors.Select(error =>
			{
				var prefix = string.IsNullOrWhiteSpace(entry.Key)
					? string.Empty
					: $"{entry.Key.Split('.').Last()}: ";
				return prefix + error.ErrorMessage;
			}))
			.Distinct(StringComparer.Ordinal)
			.ToList();

		var message = validationErrors.Count > 0
			? string.Join(" ", validationErrors)
			: "One or more validation errors occurred.";

		return new BadRequestObjectResult(new ApiErrorResponse
		{
			ErrorCode = "VALIDATION_ERROR",
			Message = message,
			Details = string.Join(Environment.NewLine, validationErrors),
			TraceId = context.HttpContext.TraceIdentifier
		});
	};
});

// Configure SignalR with iOS-optimized timeouts and stateful reconnect support
builder.Services.AddSignalR(options =>
{
    // Server timeout: How long to wait for a message from the client
    // Set higher for iOS which can suspend WebSocket for 10-30 seconds
    options.ClientTimeoutInterval = TimeSpan.FromSeconds(60);

    // Keep alive interval: How often to ping the client
    options.KeepAliveInterval = TimeSpan.FromSeconds(15);

    // Enable detailed errors in development
    options.EnableDetailedErrors = builder.Environment.IsDevelopment();

    // Allow larger messages for complex state transfers
    options.MaximumReceiveMessageSize = 256 * 1024; // 256KB

    // Stateful reconnect buffer size (for .NET 10 stateful reconnect)
    options.StatefulReconnectBufferSize = 100 * 1024; // 100KB
});

builder.Services.Configure<DeveloperModeOptions>(builder.Configuration.GetSection(DeveloperModeOptions.SectionName));
builder.Services.AddWorkerServices();
builder.Services.AddVibeSwarmData(connectionString, databaseProvider);
builder.Services.AddSingleton<ISystemCommandRunner, SystemCommandRunner>();
builder.Services.AddSingleton<IDeveloperModeService, DeveloperUpdateService>();
builder.Services.Configure<UpdateOptions>(
    builder.Configuration.GetSection(UpdateOptions.SectionName));
builder.Services.AddHttpClient(GitHubReleaseClient.HttpClientName, (sp, client) =>
{
    client.BaseAddress = new Uri(sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<UpdateOptions>>().Value.ApiBaseUrl);
    GitHubReleaseClient.ConfigureClient(client);
});
builder.Services.AddSingleton<IGitHubReleaseClient, GitHubReleaseClient>();
builder.Services.AddSingleton<IInstalledRuntimeProvider, DotnetInstalledRuntimeProvider>();
builder.Services.AddSingleton<IReleasePackageStager, ReleasePackageStager>();
builder.Services.AddSingleton(sp => ActivatorUtilities.CreateInstance<AppUpdateService>(sp));
builder.Services.AddSingleton<IAppUpdateService>(sp => sp.GetRequiredService<AppUpdateService>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<AppUpdateService>());

builder.Services.AddIdentity<ApplicationUser, IdentityRole<Guid>>(options =>
{
    // Password requirements
    options.Password.RequireDigit = true;
    options.Password.RequireLowercase = true;
    options.Password.RequireUppercase = true;
    options.Password.RequireNonAlphanumeric = false;
    options.Password.RequiredLength = 8;

    // Lockout settings (brute force protection)
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.AllowedForNewUsers = true;

    // User settings
    options.User.RequireUniqueEmail = false;
    options.SignIn.RequireConfirmedAccount = false;
})
.AddEntityFrameworkStores<VibeSwarmDbContext>()
.AddDefaultTokenProviders();

// Configure authentication cookies
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.Name = "VibeSwarm.Auth";
    options.CookieManager = new SchemeScopedCookieManager();

    // Default expiration for session cookies (when Remember Me is NOT checked)
    // This is the server-side ticket lifetime
    options.ExpireTimeSpan = TimeSpan.FromDays(365); // 1 year for persistent sessions
    options.SlidingExpiration = true; // Refresh the cookie on each request when past halfway

    options.LoginPath = "/login";
    options.LogoutPath = "/logout";
    options.AccessDeniedPath = "/access-denied";

    // Handle persistent cookies for "Remember Me" - this ensures the cookie
    // persists across browser/app restarts, rebuilds, and updates
    options.Events.OnSigningIn = context =>
    {
        if (context.Properties.IsPersistent)
        {
            // When Remember Me is checked, make the cookie last for 1 year
            // The cookie will be refreshed via sliding expiration on each visit
            context.Properties.ExpiresUtc = DateTimeOffset.UtcNow.AddDays(365);
            context.Properties.IsPersistent = true;
        }
        else
        {
            // Session cookie - expires when browser closes
            context.Properties.ExpiresUtc = DateTimeOffset.UtcNow.AddHours(8);
        }
        return Task.CompletedTask;
    };

    // Important: Don't redirect on API calls - return 401 instead
    options.Events.OnRedirectToLogin = context =>
    {
        // If this is an API call or AJAX request, return 401 instead of redirecting
        if (context.Request.Path.StartsWithSegments("/api") ||
            context.Request.Headers["X-Requested-With"] == "XMLHttpRequest")
        {
            context.Response.StatusCode = 401;
            return Task.CompletedTask;
        }

        context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    };
});

// Register SignalR job update service, which also sends job push notifications
builder.Services.AddSingleton<JobPushNotifier>();
builder.Services.AddSingleton<IJobUpdateService, SignalRJobUpdateService>();

// Register interaction response service (singleton for cross-service communication)
builder.Services.AddSingleton<IInteractionResponseService, InMemoryInteractionResponseService>();

var app = builder.Build();

// Apply pending migrations on startup and initialize admin user
using (var scope = app.Services.CreateScope())
{
    // Migrations belong to the provider-specific context, so they must be applied through
    // one of those rather than the injected VibeSwarmDbContext (which owns no migrations).
    await using (var migrationContext = VibeSwarm.Shared.Data.DataServiceExtensions
        .CreateMigrationContext(connectionString, databaseProvider))
    {
        await migrationContext.Database.MigrateAsync();
    }

    // Before anything can run a job, git or a build in one of them. Not guarded: starting without
    // knowing which projects are protected would run their code as if it were trusted.
    await VibeSwarm.Web.Safety.ProjectSafetyService.LoadCheckoutsAsync(
        scope.ServiceProvider.GetRequiredService<VibeSwarmDbContext>());

    // Every provider has a default profile; providers from before profiles get theirs here.
    try
    {
        await VibeSwarm.Web.Services.ProfileService.EnsureProviderDefaultsAsync(
            scope.ServiceProvider.GetRequiredService<VibeSwarmDbContext>());
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Could not create default profiles: {ex.Message}");
    }

    // The app only shows profiles, so settings saved as a bare provider, model and reasoning
    // (from before profiles, or left by an import) are linked to the profile that matches them.
    try
    {
        await VibeSwarm.Web.Services.ProfileService.EnsureSettingsHaveProfilesAsync(
            scope.ServiceProvider.GetRequiredService<VibeSwarmDbContext>());
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Could not link settings to profiles: {ex.Message}");
    }

    // Serve HTTP only unless HTTPS is turned on in Settings, so LAN and VPN browsers don't
    // hit a self-signed certificate warning. Read once here; changing it needs a restart.
    var enableHttps = await scope.ServiceProvider.GetRequiredService<VibeSwarmDbContext>().AppSettings
        .AsNoTracking()
        .OrderBy(s => s.Id)
        .Select(s => s.EnableHttps)
        .FirstOrDefaultAsync();
    var serverUrls = VibeSwarm.Web.ServerUrlResolver.Resolve(app.Configuration[WebHostDefaults.ServerUrlsKey], enableHttps);
    if (serverUrls.Message is not null)
    {
        Console.WriteLine(serverUrls.Message);
    }

    if (serverUrls.ServesHttps && !File.Exists(certPath))
    {
        Console.WriteLine("Generating self-signed certificate for HTTPS...");

        var cert = VibeSwarm.Web.CertificateGenerator.GenerateSelfSignedCertificate("VibeSwarm");
        var certBytes = cert.Export(X509ContentType.Pfx, certPassword);
        File.WriteAllBytes(certPath, certBytes);

        Console.WriteLine($"Self-signed certificate created at: {certPath}");
        Console.WriteLine("Using self-signed certificate. Your browser will show a security warning - this is expected.");
    }

    app.Urls.Clear();
    foreach (var url in serverUrls.Urls)
    {
        app.Urls.Add(url);
    }

    // Initialize admin user and roles
    var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
    var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    await DatabaseSeeder.InitializeAdminUserAsync(userManager, roleManager, builder.Configuration, logger);

    // Auto-detect and register CLI coding agents
    var agentDetection = scope.ServiceProvider.GetRequiredService<AgentDetectionService>();
    await agentDetection.DetectAndRegisterAsync();

    // Check if users exist and set appropriate flags
    var userCount = userManager.Users.Count();
    if (userCount == 0)
    {
        // Check if setup is required (no env credentials configured)
        var setupRequired = DatabaseSeeder.IsSetupRequired(userManager, builder.Configuration);

        if (setupRequired)
        {
            logger.LogInformation(
                "====================================================\n" +
                "INITIAL SETUP REQUIRED\n" +
                "Navigate to the application to complete setup.\n" +
                "You will be redirected to create your admin account.\n" +
                "====================================================");
            Environment.SetEnvironmentVariable("VIBESWARM_SETUP_REQUIRED", "true");
        }
        else
        {
            // Credentials were configured but user creation failed
            logger.LogWarning(
                "====================================================\n" +
                "WARNING: No users exist in the database!\n" +
                "Admin user creation may have failed.\n" +
                "Check your DEFAULT_ADMIN_PASS meets password requirements.\n" +
                "====================================================");
        }

        Environment.SetEnvironmentVariable("VIBESWARM_NO_USERS", "true");
    }
    else
    {
        logger.LogInformation("Database initialized with {UserCount} user(s)", userCount);
        Environment.SetEnvironmentVariable("VIBESWARM_NO_USERS", "false");
        Environment.SetEnvironmentVariable("VIBESWARM_SETUP_REQUIRED", "false");
    }
}

// HTTPS redirection disabled - reverse proxy handles TLS termination
// app.UseHttpsRedirection();

// Add global exception handling middleware for API endpoints
app.UseVibeSwarmExceptionHandling();

app.UseSecurityHeaders();

// Serve Blazor WebAssembly static files
app.UseBlazorFrameworkFiles();
app.UseStaticFiles(new StaticFileOptions
{
    // site.css and the app's scripts keep their names across releases. Without a header,
    // browsers cache them by heuristic for hours, so a phone showed the new app with the old
    // styles after a redeploy. no-cache makes them revalidate: a 304 when nothing changed.
    OnPrepareResponse = context =>
    {
        var path = context.Context.Request.Path;
        if (!path.StartsWithSegments("/_framework")
            && (path.Value?.EndsWith(".css", StringComparison.OrdinalIgnoreCase) == true
                || path.Value?.EndsWith(".js", StringComparison.OrdinalIgnoreCase) == true))
        {
            context.Context.Response.Headers.CacheControl = "no-cache";
        }
    }
});
app.UseRouting();

// Add setup required middleware before authentication
// This ensures users are redirected to setup before auth checks
app.UseSetupRequired();

app.UseAuthentication();
app.UseAuthorization();

// Map API controllers
app.MapControllers();

// Map auth endpoints and certificate endpoints
app.MapAuthEndpoints();
app.MapCertificateEndpoints();

// Map Razor Pages (Login, Setup)
app.MapRazorPages();

// Map SignalR hub
app.MapHub<JobHub>("/hubs/job");

// Fallback to WASM entry point for client-side routing
app.MapFallbackToFile("index.html");

app.Run();
