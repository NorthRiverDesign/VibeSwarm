using Microsoft.Extensions.DependencyInjection;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.VersionControl;

namespace VibeSwarm.Web.Services;

public static class WorkerServiceExtensions
{
    public static IServiceCollection AddWorkerServices(this IServiceCollection services)
    {
        // Version control services
		services.AddVersionControlServices();

		// Core services for job coordination
		services.AddSingleton<IProviderHealthTracker, ProviderHealthTracker>();
		services.AddSingleton<JobQueueManager>();
		services.AddSingleton<IJobCoordinatorService, JobCoordinatorService>();
		services.AddSingleton<ProcessSupervisor>();
		services.AddSingleton<JobProcessingService>();
		services.AddSingleton<ISystemMetricsService, SystemMetricsService>();
		services.AddScoped<JobScheduleProcessor>();
		services.AddScoped<AutoDeployProcessor>();

		// Background services
		services.AddHostedService(sp => sp.GetRequiredService<JobProcessingService>());
		services.AddHostedService<JobScheduleBackgroundService>();
		services.AddHostedService<AutoDeployBackgroundService>();
		services.AddHostedService<JobWatchdogService>();
		services.AddHostedService<JobCompletionMonitorService>();
		services.AddHostedService<IdeasProcessingService>();
		services.AddHostedService<AutoPilotBackgroundService>();
		services.AddHostedService<SwarmBackgroundService>();
		services.AddHostedService<ProviderCliUpdateService>();

        return services;
    }
}
