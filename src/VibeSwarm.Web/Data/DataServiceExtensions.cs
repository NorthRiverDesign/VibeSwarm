using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VibeSwarm.Shared.Services;
using VibeSwarm.Web.Services;
using VibeSwarm.Web.Safety;

namespace VibeSwarm.Shared.Data;

public static class DataServiceExtensions
{
    /// <summary>
    /// Supported database provider aliases mapped to canonical names.
    /// </summary>
	private static readonly Dictionary<string, string> ProviderAliases = new(StringComparer.OrdinalIgnoreCase)
	{
		["sqlite"] = "sqlite",
		["mysql"] = "mysql",
		["mariadb"] = "mysql",
	};

    public static IServiceCollection AddVibeSwarmData(
        this IServiceCollection services,
        string connectionString,
        string databaseProvider = "sqlite")
	{
		services.AddDbContext<VibeSwarmDbContext>(options =>
		{
			ConfigureDbContext(options, connectionString, databaseProvider);
		});

		services.AddScoped<IProviderService, ProviderService>();
		services.AddSingleton<IDatabaseRuntimeConfigurationStore>(_ => new DatabaseRuntimeConfigurationStore());
		services.AddHttpClient(EnvironmentAccessService.HttpClientName);
		services.AddSingleton(sp => new EnvironmentAccessService(
			sp.GetService<IHttpClientFactory>(),
			sp.GetService<Microsoft.Extensions.Logging.ILogger<EnvironmentAccessService>>()));
		services.AddSingleton<IEnvironmentAccessService>(sp => sp.GetRequiredService<EnvironmentAccessService>());
		services.AddSingleton<IServerEnvironmentSsh>(sp => sp.GetRequiredService<EnvironmentAccessService>());
		services.AddSingleton<IProjectEnvironmentCredentialService, ProjectEnvironmentCredentialService>();
		services.AddScoped<CredentialService>();
		services.AddScoped<ICredentialService>(sp => sp.GetRequiredService<CredentialService>());
		services.AddScoped<IJobCredentialSource>(sp => sp.GetRequiredService<CredentialService>());
		services.AddScoped<IProjectService, ProjectService>();
		services.AddScoped<IJobService, JobService>();
		services.AddScoped<IJobScheduleService, JobScheduleService>();
		services.AddScoped<IJobTemplateService, JobTemplateService>();
		services.AddScoped<ISettingsService, SettingsService>();
		services.AddSingleton<ProjectQueueHolds>();
		services.AddSingleton<JobHelperSessions>();
		services.AddSingleton<JobTotpSessions>();
		services.AddScoped<IJobQueueControlService, JobQueueControlService>();
		services.AddScoped<ICriticalErrorLogService, CriticalErrorLogService>();
		services.AddScoped<ISkillService, SkillService>();
		services.AddScoped<ISkillStorageService, SkillStorageService>();
		services.AddScoped<ISkillInstaller, ZipSkillInstaller>();
		services.AddScoped<ISkillInstaller, MarketplaceSkillInstaller>();
		services.AddScoped<ISkillInstaller, LocalPathSkillInstaller>();
		services.AddScoped<ISkillInstallerService, SkillInstallerService>();
		services.AddMemoryCache();
		services.AddScoped<IGitHubSkillCatalogClient, GitHubSkillCatalogClient>();
		services.AddHttpClient(GitHubSkillCatalogClient.HttpClientName, client =>
		{
			client.BaseAddress = new Uri("https://api.github.com/");
			client.DefaultRequestHeaders.UserAgent.ParseAdd("VibeSwarm-Skills-Installer");
			client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
			client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
			client.Timeout = TimeSpan.FromSeconds(30);
		});
		services.AddScoped<IProfileService, ProfileService>();
		services.AddScoped<IMcpConfigService, McpConfigService>();
		services.AddScoped<IProjectMemoryService, ProjectMemoryService>();
		services.AddScoped<ILocalEnvironmentSetupService, LocalEnvironmentSetupService>();
		services.AddScoped<IIdeaService, IdeaService>();
		services.AddScoped<IUserService, UserService>();
		services.AddScoped<IProviderUsageService, ProviderUsageService>();
		services.AddScoped<ProviderNoticeService>();
		services.AddScoped<IProviderNoticeService>(sp => sp.GetRequiredService<ProviderNoticeService>());
		services.AddScoped<IAutoPilotService, AutoPilotService>();
		services.AddScoped<AutoPilotService>();
		services.AddSingleton<SwarmPlanningQueue>();
		services.AddScoped<SwarmService>();
		services.AddScoped<ISwarmService>(sp => sp.GetRequiredService<SwarmService>());
		services.AddSingleton<DeploymentRunner>();
		services.AddScoped<ProjectReleaseService>();
		services.AddScoped<IProjectReleaseService>(sp => sp.GetRequiredService<ProjectReleaseService>());
		services.AddScoped<IDatabaseService, DatabaseService>();
		services.AddScoped<ICommonProviderSetupService, CommonProviderSetupService>();
		services.AddScoped<ProviderCliDetectionService>();
		services.AddSingleton<IProviderSignInService, ProviderSignInService>();
		services.AddSingleton<IFileSystemService, FileSystemService>();
        services.AddHttpClient("Inference");
        services.AddScoped<IInferenceProviderService, InferenceProviderService>();
        services.AddScoped<OllamaInferenceService>();
        services.AddScoped<GrokInferenceService>();
        services.AddScoped<IInferenceService, InferenceServiceDispatcher>();
        services.AddScoped<AgentQuestionAnswerer>();
        services.AddScoped<IFolderManagerService, FolderManagerService>();
        services.AddScoped<IReadOnlyConsultService, ReadOnlyConsultService>();
        services.AddScoped<ProjectSafetyService>();
        services.AddScoped<IProjectSafetyService>(sp => sp.GetRequiredService<ProjectSafetyService>());
        services.AddSingleton<LeadReviewRunner>();
        services.AddScoped<LeadService>();
        services.AddScoped<ILeadService>(sp => sp.GetRequiredService<LeadService>());
        services.AddScoped<ILeadAutomation>(sp => sp.GetRequiredService<LeadService>());
        services.AddScoped<AgentDetectionService>();
		services.AddScoped<PushNotificationService>();
		services.AddScoped<IPushNotificationService>(sp => sp.GetRequiredService<PushNotificationService>());
		services.AddHttpClient(PushNotificationService.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(15));

		return services;
	}

	public static void ConfigureDbContext(
		DbContextOptionsBuilder options,
		string connectionString,
		string databaseProvider = "sqlite")
	{
		var canonical = ResolveProviderName(databaseProvider);

		switch (canonical)
		{
			case "mysql":
				options.UseMySql(connectionString, GetServerVersion(connectionString));
				break;
			default:
				options.UseSqlite(connectionString);
				break;
		}

		// Surface the actual conflicting key values and the full row data when EF
		// throws tracking or SaveChanges exceptions. Without this, the error message
		// is generic and hides the offending Id.
		options.EnableSensitiveDataLogging();
		options.EnableDetailedErrors();
	}

	private static readonly ConcurrentDictionary<string, ServerVersion> ServerVersions = new(StringComparer.Ordinal);

	/// <summary>
	/// The version of the MySQL or MariaDB server, asked for once. Finding out opens a connection of
	/// its own, and context options are built for every request, static files included. A failed
	/// attempt isn't remembered, so a database that was down is asked again.
	/// </summary>
	internal static ServerVersion GetServerVersion(string connectionString, Func<string, ServerVersion>? detect = null)
		=> ServerVersions.GetOrAdd(connectionString, detect ?? ServerVersion.AutoDetect);

	/// <summary>
	/// Creates a context that owns the migration set for the given provider.
	/// </summary>
	/// <remarks>
	/// Migrations are resolved by context type, and each provider has its own set (see
	/// <see cref="SqliteVibeSwarmDbContext"/>), so <see cref="VibeSwarmDbContext"/> itself
	/// owns none and calling <c>Database.MigrateAsync()</c> on it would silently do nothing.
	/// Anything that applies migrations must go through here.
	///
	/// The returned context is a <see cref="VibeSwarmDbContext"/>, so callers can also read
	/// and write through it normally. The caller owns disposal.
	/// </remarks>
	public static VibeSwarmDbContext CreateMigrationContext(
		string connectionString,
		string databaseProvider = "sqlite")
	{
		var canonical = ResolveProviderName(databaseProvider);

		if (canonical == "mysql")
		{
			var mySqlOptions = new DbContextOptionsBuilder<MySqlVibeSwarmDbContext>();
			ConfigureDbContext(mySqlOptions, connectionString, canonical);
			return new MySqlVibeSwarmDbContext(mySqlOptions.Options);
		}

		var sqliteOptions = new DbContextOptionsBuilder<SqliteVibeSwarmDbContext>();
		ConfigureDbContext(sqliteOptions, connectionString, canonical);
		return new SqliteVibeSwarmDbContext(sqliteOptions.Options);
	}

    /// <summary>
    /// Resolves a provider alias (e.g. "mariadb") to its canonical name.
    /// Throws if the provider is not recognized.
    /// </summary>
	public static string ResolveProviderName(string provider)
	{
		if (string.IsNullOrWhiteSpace(provider))
		{
			throw new InvalidOperationException(
				$"Unsupported DATABASE_PROVIDER '{provider}'. " +
				$"Supported values: {string.Join(", ", ProviderAliases.Keys)}");
		}

		if (ProviderAliases.TryGetValue(provider, out var canonical))
			return canonical;

        throw new InvalidOperationException(
            $"Unsupported DATABASE_PROVIDER '{provider}'. " +
            $"Supported values: {string.Join(", ", ProviderAliases.Keys)}");
    }
}
