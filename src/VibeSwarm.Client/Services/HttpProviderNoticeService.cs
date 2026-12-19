using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Client.Services;

public class HttpProviderNoticeService(HttpClient http) : IProviderNoticeService
{
	public async Task<IReadOnlyList<ProviderNotice>> GetActiveAsync(CancellationToken cancellationToken = default)
		=> await http.GetJsonAsync("/api/provider-notices", new List<ProviderNotice>(), cancellationToken);

	public async Task DismissAsync(Guid id, CancellationToken cancellationToken = default)
	{
		var response = await http.PostAsync($"/api/provider-notices/{id}/dismiss", null, cancellationToken);
		response.EnsureSuccessStatusCode();
	}
}
