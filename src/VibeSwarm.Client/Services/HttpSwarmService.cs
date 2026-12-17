using System.Net.Http.Json;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Client.Services;

/// <summary>Client-side HTTP wrapper for the swarm API.</summary>
public class HttpSwarmService : ISwarmService
{
	private const string Base = "/api/swarm";
	private readonly HttpClient _http;

	public HttpSwarmService(HttpClient http) => _http = http;

	public async Task<SwarmOverview> GetOverviewAsync(CancellationToken cancellationToken = default)
		=> await _http.GetJsonAsync(Base, new SwarmOverview(), cancellationToken);

	public async Task<SwarmRun?> GetAsync(Guid runId, CancellationToken cancellationToken = default)
		=> await _http.GetJsonOrNullAsync<SwarmRun>($"{Base}/runs/{runId}", cancellationToken);

	public async Task<SwarmRunDetail?> GetDetailAsync(Guid runId, CancellationToken cancellationToken = default)
		=> await _http.GetJsonOrNullAsync<SwarmRunDetail>($"{Base}/runs/{runId}/detail", cancellationToken);

	public async Task<SwarmRun> StartAsync(SwarmRunRequest request, CancellationToken cancellationToken = default)
	{
		var response = await _http.PostAsJsonAsync($"{Base}/runs", request, cancellationToken);
		await HttpResponseErrorHelper.EnsureSuccessAsync(response, cancellationToken);
		return await response.ReadJsonAsync<SwarmRun>(null!, cancellationToken)
			?? throw new InvalidOperationException("The server didn't return the new swarm.");
	}

	public Task PauseAsync(Guid runId, CancellationToken cancellationToken = default)
		=> PostAsync($"{Base}/runs/{runId}/pause", cancellationToken);

	public Task ResumeAsync(Guid runId, CancellationToken cancellationToken = default)
		=> PostAsync($"{Base}/runs/{runId}/resume", cancellationToken);

	public Task StopAsync(Guid runId, bool now = false, CancellationToken cancellationToken = default)
		=> PostAsync($"{Base}/runs/{runId}/stop?now={(now ? "true" : "false")}", cancellationToken);

	public async Task<int> StopAllAsync(bool now = false, CancellationToken cancellationToken = default)
	{
		var response = await _http.PostAsync($"{Base}/stop-all?now={(now ? "true" : "false")}", null, cancellationToken);
		await HttpResponseErrorHelper.EnsureSuccessAsync(response, cancellationToken);
		return await response.ReadJsonAsync(0, cancellationToken);
	}

	private async Task PostAsync(string url, CancellationToken cancellationToken)
	{
		var response = await _http.PostAsync(url, null, cancellationToken);
		await HttpResponseErrorHelper.EnsureSuccessAsync(response, cancellationToken);
	}
}
