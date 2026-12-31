using System.Net.Http.Json;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Client.Services;

public class HttpProjectSafetyService : IProjectSafetyService
{
	private readonly HttpClient _http;

	public HttpProjectSafetyService(HttpClient http) => _http = http;

	public async Task<ProjectSafetyStatus?> GetStatusAsync(Guid projectId, CancellationToken cancellationToken = default)
		=> await _http.GetJsonOrNullAsync<ProjectSafetyStatus>($"/api/projects/{projectId}/safety", cancellationToken);

	public Task<ProjectSafetyStatus?> ScanAsync(Guid projectId, CancellationToken cancellationToken = default)
		=> PostAsync($"/api/projects/{projectId}/safety/scan", null, cancellationToken);

	public Task<ProjectSafetyStatus?> AllowAsync(Guid projectId, IReadOnlyCollection<string> fingerprints, CancellationToken cancellationToken = default)
		=> PostAsync($"/api/projects/{projectId}/safety/allow", JsonContent.Create(fingerprints), cancellationToken);

	public Task<ProjectSafetyStatus?> ReviewAsync(Guid projectId, CancellationToken cancellationToken = default)
		=> PostAsync($"/api/projects/{projectId}/safety/review", null, cancellationToken);

	public async Task SetTrustAsync(IReadOnlyCollection<ProjectTrustChoice> choices, CancellationToken cancellationToken = default)
	{
		var response = await _http.PostAsJsonAsync("/api/projects/trust", choices, cancellationToken);
		await HttpResponseErrorHelper.EnsureSuccessAsync(response, cancellationToken);
	}

	private async Task<ProjectSafetyStatus?> PostAsync(string url, HttpContent? content, CancellationToken cancellationToken)
	{
		var response = await _http.PostAsync(url, content, cancellationToken);
		await HttpResponseErrorHelper.EnsureSuccessAsync(response, cancellationToken, "That project is gone.");
		return await response.ReadJsonOrNullAsync<ProjectSafetyStatus>(cancellationToken);
	}
}
