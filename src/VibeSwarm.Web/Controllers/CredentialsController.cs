using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Web.Controllers;

/// <summary>
/// Saved logins for outside services that jobs may use. Reads say whether a password, 2FA key or
/// token is saved, never what it is.
/// </summary>
[ApiController]
[Route("api/credentials")]
[Authorize]
public class CredentialsController : ControllerBase
{
	private readonly ICredentialService _credentialService;

	public CredentialsController(ICredentialService credentialService)
	{
		_credentialService = credentialService;
	}

	[HttpGet]
	public async Task<IActionResult> GetAll(CancellationToken ct) => Ok(await _credentialService.GetAllAsync(ct));

	[HttpGet("{id:guid}")]
	public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
	{
		var credential = await _credentialService.GetByIdAsync(id, ct);
		return credential == null ? NotFound() : Ok(credential);
	}

	[HttpPost]
	public Task<IActionResult> Create([FromBody] Credential credential, CancellationToken ct)
		=> ExecuteMutationAsync(() => _credentialService.CreateAsync(credential, ct));

	[HttpPut("{id:guid}")]
	public Task<IActionResult> Update(Guid id, [FromBody] Credential credential, CancellationToken ct)
	{
		credential.Id = id;
		return ExecuteMutationAsync(() => _credentialService.UpdateAsync(credential, ct));
	}

	[HttpDelete("{id:guid}")]
	public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
	{
		await _credentialService.DeleteAsync(id, ct);
		return Ok();
	}

	private async Task<IActionResult> ExecuteMutationAsync<T>(Func<Task<T>> action)
	{
		try
		{
			return Ok(await action());
		}
		catch (Exception ex) when (ex is ValidationException or InvalidOperationException)
		{
			return BadRequest(new { message = ex.Message });
		}
	}
}
