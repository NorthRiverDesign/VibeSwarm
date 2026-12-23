using VibeSwarm.Shared.Models;

namespace VibeSwarm.Shared.Services;

/// <summary>Measures the host and the processes of its running jobs.</summary>
public interface ISystemMetricsService
{
	Task<SystemMetrics> GetAsync(CancellationToken cancellationToken = default);
}
