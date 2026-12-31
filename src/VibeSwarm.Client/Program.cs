using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using VibeSwarm.Client;
using VibeSwarm.Client.Auth;
using VibeSwarm.Client.Services;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.VersionControl;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// Register the CookieHandler for browser fetch credential inclusion
builder.Services.AddTransient<CookieHandler>();

// Configure HttpClient with the CookieHandler for cookie authentication
// This ensures credentials (cookies) are included with all requests,
// which is critical for iOS Safari's stricter cookie policies.
// Timeout is set to InfiniteTimeSpan so that per-request CancellationTokens
// (e.g., the 5-minute window for inference) are the sole timeout mechanism.
builder.Services.AddHttpClient("VibeSwarm", client =>
{
    client.BaseAddress = new Uri(builder.HostEnvironment.BaseAddress);
    client.Timeout = Timeout.InfiniteTimeSpan;
}).AddHttpMessageHandler<CookieHandler>();

// Register the default HttpClient as the named client for DI
builder.Services.AddScoped(sp =>
{
    var factory = sp.GetRequiredService<IHttpClientFactory>();
    return factory.CreateClient("VibeSwarm");
});

// HTTP service implementations
builder.Services.AddScoped<ProfileComposer>();
builder.Services.AddScoped<IJobService, HttpJobService>();
builder.Services.AddScoped<IJobScheduleService, HttpJobScheduleService>();
builder.Services.AddScoped<IJobTemplateService, HttpJobTemplateService>();
builder.Services.AddScoped<IProjectService, HttpProjectService>();
builder.Services.AddScoped<IProjectSafetyService, HttpProjectSafetyService>();
builder.Services.AddScoped<IFolderManagerService, HttpFolderManagerService>();
builder.Services.AddScoped<ILeadService, HttpLeadService>();
builder.Services.AddScoped<HttpProviderService>();
builder.Services.AddScoped<IProviderService>(sp => sp.GetRequiredService<HttpProviderService>());
builder.Services.AddScoped<ICommonProviderSetupService, HttpCommonProviderSetupService>();
builder.Services.AddScoped<IProviderSignInService, HttpProviderSignInService>();
builder.Services.AddScoped<IProviderNoticeService, HttpProviderNoticeService>();
builder.Services.AddScoped<ISystemMetricsService, HttpSystemMetricsService>();
builder.Services.AddScoped<ISkillService, HttpSkillService>();
builder.Services.AddScoped<ICredentialService, HttpCredentialService>();
builder.Services.AddScoped<HttpSkillInstallerService>();
builder.Services.AddScoped<ISkillInstallerService>(sp => sp.GetRequiredService<HttpSkillInstallerService>());
builder.Services.AddScoped<IProfileService, HttpProfileService>();
builder.Services.AddScoped<ISettingsService, HttpSettingsService>();
builder.Services.AddScoped<IPushNotificationService, HttpPushNotificationService>();
builder.Services.AddScoped<IJobQueueControlService, HttpJobQueueControlService>();
builder.Services.AddScoped<IDeveloperModeService, HttpDeveloperModeService>();
builder.Services.AddScoped<IAppUpdateService, HttpAppUpdateService>();
builder.Services.AddScoped<ICriticalErrorLogService, HttpCriticalErrorLogService>();
builder.Services.AddScoped<IIdeaService, HttpIdeaService>();
builder.Services.AddScoped<IUserService, HttpUserService>();
builder.Services.AddScoped<IFileSystemService, HttpFileSystemService>();
builder.Services.AddScoped<IVersionControlService, HttpVersionControlService>();
builder.Services.AddScoped<HttpInferenceProviderService>();
builder.Services.AddScoped<IInferenceProviderService>(sp => sp.GetRequiredService<HttpInferenceProviderService>());
builder.Services.AddScoped<IInferenceService, HttpInferenceService>();
builder.Services.AddScoped<IAutoPilotService, HttpAutoPilotService>();
builder.Services.AddScoped<ISwarmService, HttpSwarmService>();
builder.Services.AddScoped<IProjectReleaseService, HttpProjectReleaseService>();
builder.Services.AddScoped<IEnvironmentAccessService, HttpEnvironmentAccessService>();
builder.Services.AddScoped<IDatabaseService, HttpDatabaseService>();

// Search service
builder.Services.AddScoped<HttpSearchService>();

// UI services
builder.Services.AddScoped<NotificationService>();
builder.Services.AddScoped<ChangePasswordModalService>();
builder.Services.AddScoped<ThemeService>();
builder.Services.AddScoped<AppTimeZoneService>();
builder.Services.AddScoped<QueuePanelStateService>();
builder.Services.AddScoped<AppResumeService>();
builder.Services.AddScoped<ViewSnapshotCache>();
builder.Services.AddScoped<DeveloperUpdateOverlayService>();

// Auth
builder.Services.AddAuthorizationCore();
builder.Services.AddScoped<CookieAuthenticationStateProvider>();
builder.Services.AddScoped<AuthenticationStateProvider>(sp => sp.GetRequiredService<CookieAuthenticationStateProvider>());

await builder.Build().RunAsync();
