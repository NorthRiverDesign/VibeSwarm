using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Web.Controllers;

[ApiController]
[Route("api/provider-notices")]
[Authorize]
public class ProviderNoticesController(IProviderNoticeService noticeService) : ControllerBase
{
	[HttpGet]
	public async Task<IActionResult> GetActive(CancellationToken ct) => Ok(await noticeService.GetActiveAsync(ct));

	[HttpPost("{id:guid}/dismiss")]
	public async Task<IActionResult> Dismiss(Guid id, CancellationToken ct)
	{
		await noticeService.DismissAsync(id, ct);
		return NoContent();
	}
}
