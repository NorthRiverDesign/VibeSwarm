using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Client.Services;

public class HttpSystemMetricsService(HttpClient http) : ISystemMetricsService
{
	public async Task<SystemMetrics> GetAsync(CancellationToken cancellationToken = default)
		=> await http.GetJsonAsync("/api/system-metrics", new SystemMetrics(), cancellationToken);
}
