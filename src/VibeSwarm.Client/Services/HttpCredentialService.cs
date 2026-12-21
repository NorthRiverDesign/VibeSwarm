using System.Net.Http.Json;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Client.Services;

public class HttpCredentialService : ICredentialService
{
	private readonly HttpClient _http;

	public HttpCredentialService(HttpClient http) => _http = http;

	public Task<List<Credential>> GetAllAsync(CancellationToken cancellationToken = default)
		=> _http.GetJsonAsync("/api/credentials", new List<Credential>(), cancellationToken);

	public Task<Credential?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
		=> _http.GetJsonOrNullAsync<Credential>($"/api/credentials/{id}", cancellationToken);

	public async Task<Credential> CreateAsync(Credential credential, CancellationToken cancellationToken = default)
	{
		var response = await _http.PostAsJsonAsync("/api/credentials", credential, cancellationToken);
		await HttpResponseErrorHelper.EnsureSuccessAsync(response, cancellationToken);
		return await response.ReadJsonAsync(credential, cancellationToken);
	}

	public async Task<Credential> UpdateAsync(Credential credential, CancellationToken cancellationToken = default)
	{
		var response = await _http.PutAsJsonAsync($"/api/credentials/{credential.Id}", credential, cancellationToken);
		await HttpResponseErrorHelper.EnsureSuccessAsync(response, cancellationToken, "That credential no longer exists.");
		return await response.ReadJsonAsync(credential, cancellationToken);
	}

	public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
	{
		var response = await _http.DeleteAsync($"/api/credentials/{id}", cancellationToken);
		await HttpResponseErrorHelper.EnsureSuccessAsync(response, cancellationToken);
	}
}
