using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Web.Controllers;

[ApiController]
[Route("api/projects")]
[Authorize]
public class ProjectSafetyController : ControllerBase
{
	private readonly IProjectSafetyService _safety;

	public ProjectSafetyController(IProjectSafetyService safety) => _safety = safety;

	[HttpGet("{projectId:guid}/safety")]
	public async Task<IActionResult> GetStatus(Guid projectId, CancellationToken ct)
		=> Respond(await _safety.GetStatusAsync(projectId, ct));

	[HttpPost("{projectId:guid}/safety/scan")]
	public async Task<IActionResult> Scan(Guid projectId, CancellationToken ct)
		=> Respond(await _safety.ScanAsync(projectId, ct));

	[HttpPost("{projectId:guid}/safety/allow")]
	public async Task<IActionResult> Allow(Guid projectId, [FromBody] List<string> fingerprints, CancellationToken ct)
		=> Respond(await _safety.AllowAsync(projectId, fingerprints, ct));

	[HttpPost("{projectId:guid}/safety/review")]
	public async Task<IActionResult> Review(Guid projectId, CancellationToken ct)
		=> Respond(await _safety.ReviewAsync(projectId, ct));

	[HttpPost("trust")]
	public async Task<IActionResult> SetTrust([FromBody] List<ProjectTrustChoice> choices, CancellationToken ct)
	{
		await _safety.SetTrustAsync(choices, ct);
		return Ok();
	}

	private IActionResult Respond(ProjectSafetyStatus? status) => status == null ? NotFound() : Ok(status);
}
