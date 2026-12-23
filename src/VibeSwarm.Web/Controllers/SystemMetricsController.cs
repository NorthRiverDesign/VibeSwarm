using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Web.Controllers;

[ApiController]
[Route("api/system-metrics")]
[Authorize]
public class SystemMetricsController(ISystemMetricsService metricsService) : ControllerBase
{
	[HttpGet]
	public async Task<IActionResult> Get(CancellationToken ct) => Ok(await metricsService.GetAsync(ct));
}
