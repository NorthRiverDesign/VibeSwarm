using System.Net.Http.Json;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Client.Services;

/// <summary>
/// Client-side HTTP wrapper for environment checks and the SSH key jobs use for servers.
/// </summary>
public class HttpEnvironmentAccessService : IEnvironmentAccessService
{
	private const string Base = "/api/environments";
	private readonly HttpClient _http;

	public HttpEnvironmentAccessService(HttpClient http) => _http = http;

	public async Task<EnvironmentCheckResult> CheckAsync(EnvironmentCheckRequest request, CancellationToken cancellationToken = default)
	{
		var response = await _http.PostAsJsonAsync($"{Base}/check", request, cancellationToken);
		await HttpResponseErrorHelper.EnsureSuccessAsync(response, cancellationToken);
		return await response.ReadJsonAsync(new EnvironmentCheckResult { Message = "Couldn't read the check result." }, cancellationToken);
	}

	public async Task<EnvironmentSshKey> GetSshKeyAsync(CancellationToken cancellationToken = default)
		=> await _http.GetJsonAsync($"{Base}/ssh-key", new EnvironmentSshKey { Error = "Couldn't load this machine's SSH key." }, cancellationToken);

	public async Task<EnvironmentSshKey> CreateSshKeyAsync(CancellationToken cancellationToken = default)
	{
		var response = await _http.PostAsync($"{Base}/ssh-key", null, cancellationToken);
		await HttpResponseErrorHelper.EnsureSuccessAsync(response, cancellationToken);
		return await response.ReadJsonAsync(new EnvironmentSshKey { Error = "Couldn't read the new key." }, cancellationToken);
	}
}
