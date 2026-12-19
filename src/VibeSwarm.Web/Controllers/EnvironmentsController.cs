using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Web.Controllers;

[ApiController]
[Route("api/environments")]
[Authorize]
public class EnvironmentsController : ControllerBase
{
	private readonly IEnvironmentAccessService _accessService;

	public EnvironmentsController(IEnvironmentAccessService accessService) => _accessService = accessService;

	[HttpPost("check")]
	public async Task<IActionResult> Check([FromBody] EnvironmentCheckRequest request, CancellationToken ct)
		=> Ok(await _accessService.CheckAsync(request, ct));

	[HttpGet("ssh-key")]
	public async Task<IActionResult> GetSshKey(CancellationToken ct)
		=> Ok(await _accessService.GetSshKeyAsync(ct));

	[HttpPost("ssh-key")]
	public async Task<IActionResult> CreateSshKey(CancellationToken ct)
		=> Ok(await _accessService.CreateSshKeyAsync(ct));
}
