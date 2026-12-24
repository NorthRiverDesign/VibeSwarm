using System.Net.Http.Json;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Client.Services;

/// <summary>
/// Client-side HTTP wrapper for a project's release (deploy) endpoints.
/// </summary>
public class HttpProjectReleaseService : IProjectReleaseService
{
	private readonly HttpClient _http;
	public HttpProjectReleaseService(HttpClient http) => _http = http;

	private static string Base(Guid projectId) => $"/api/projects/{projectId}/release";

	public async Task<ProjectReleaseStatus> GetStatusAsync(Guid projectId, CancellationToken ct = default)
		=> await _http.GetJsonAsync(Base(projectId), new ProjectReleaseStatus { Error = "Couldn't load the release status." }, ct);

	public async Task<Dictionary<Guid, int>> GetPendingCountsAsync(CancellationToken ct = default)
		=> await _http.GetJsonAsync("/api/projects/release/pending", new Dictionary<Guid, int>(), ct);

	public async Task<List<ProjectDeployment>> GetDeploymentsAsync(CancellationToken ct = default)
		=> await _http.GetJsonAsync("/api/deployments", new List<ProjectDeployment>(), ct);

	public async Task StartDeploysAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct = default)
	{
		using var response = await _http.PostAsJsonAsync("/api/deployments/deploy", projectIds, ct);
		await HttpResponseErrorHelper.EnsureSuccessAsync(response, ct);
	}

	public async Task<DeployResult> DeployAsync(Guid projectId, CancellationToken ct = default)
	{
		var response = await _http.PostAsync($"{Base(projectId)}/deploy", null, ct);
		await HttpResponseErrorHelper.EnsureSuccessAsync(response, ct);
		return await response.ReadJsonAsync(new DeployResult { Outcome = DeployOutcome.Failed, Message = "Couldn't read the deploy result." }, ct);
	}
}
