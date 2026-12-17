using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Web.Controllers;

[ApiController]
[Route("api/swarm")]
[Authorize]
public class SwarmController : ControllerBase
{
	private readonly ISwarmService _swarm;

	public SwarmController(ISwarmService swarm) => _swarm = swarm;

	[HttpGet]
	public async Task<IActionResult> GetOverview(CancellationToken ct) => Ok(await _swarm.GetOverviewAsync(ct));

	[HttpGet("runs/{runId:guid}")]
	public async Task<IActionResult> Get(Guid runId, CancellationToken ct)
	{
		var run = await _swarm.GetAsync(runId, ct);
		return run == null ? NotFound() : Ok(run);
	}

	[HttpGet("runs/{runId:guid}/detail")]
	public async Task<IActionResult> GetDetail(Guid runId, CancellationToken ct)
	{
		var detail = await _swarm.GetDetailAsync(runId, ct);
		return detail == null ? NotFound() : Ok(detail);
	}

	[HttpPost("runs")]
	public Task<IActionResult> Start([FromBody] SwarmRunRequest request, CancellationToken ct)
		=> RunAsync(async () => Ok(await _swarm.StartAsync(request, ct)));

	[HttpPost("runs/{runId:guid}/pause")]
	public Task<IActionResult> Pause(Guid runId, CancellationToken ct)
		=> RunAsync(async () => { await _swarm.PauseAsync(runId, ct); return Ok(); });

	[HttpPost("runs/{runId:guid}/resume")]
	public Task<IActionResult> Resume(Guid runId, CancellationToken ct)
		=> RunAsync(async () => { await _swarm.ResumeAsync(runId, ct); return Ok(); });

	[HttpPost("runs/{runId:guid}/stop")]
	public Task<IActionResult> Stop(Guid runId, [FromQuery] bool now, CancellationToken ct)
		=> RunAsync(async () => { await _swarm.StopAsync(runId, now, ct); return Ok(); });

	[HttpPost("stop-all")]
	public Task<IActionResult> StopAll([FromQuery] bool now, CancellationToken ct)
		=> RunAsync(async () => Ok(await _swarm.StopAllAsync(now, ct)));

	private async Task<IActionResult> RunAsync(Func<Task<IActionResult>> action)
	{
		try
		{
			return await action();
		}
		catch (InvalidOperationException ex)
		{
			return BadRequest(new { error = ex.Message });
		}
	}
}
