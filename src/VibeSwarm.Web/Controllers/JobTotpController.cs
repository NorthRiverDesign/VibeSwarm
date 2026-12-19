using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VibeSwarm.Shared.Services;
using VibeSwarm.Web.Services;

namespace VibeSwarm.Web.Controllers;

/// <summary>
/// Answers a running job's APP_&lt;NAME&gt;_TOTP command with the login's current 2FA code. As with
/// <c>vibeswarm-ask</c>, the run's token stands in for a login, and the reply is plain text.
/// </summary>
[ApiController]
[Route("api/jobs/{id:guid}/environments/{environmentId:guid}/totp")]
[AllowAnonymous]
public class JobTotpController : ControllerBase
{
	// Lands the wait just inside the next time step rather than on its edge.
	private static readonly TimeSpan StepMargin = TimeSpan.FromMilliseconds(250);

	private readonly JobTotpSessions _sessions;
	private readonly TimeProvider _timeProvider;

	public JobTotpController(JobTotpSessions sessions, TimeProvider? timeProvider = null)
	{
		_sessions = sessions;
		_timeProvider = timeProvider ?? TimeProvider.System;
	}

	[HttpGet]
	public async Task<IActionResult> Get(Guid id, Guid environmentId, CancellationToken cancellationToken)
	{
		var session = _sessions.Find(id, Request.Headers[JobHelperCommand.TokenHeader].ToString());
		if (session == null)
		{
			return Reply(StatusCodes.Status401Unauthorized, "This job has no 2FA codes to give right now.");
		}

		if (!session.Keys.TryGetValue(environmentId, out var key))
		{
			return Reply(StatusCodes.Status404NotFound, "This job has no 2FA key for that environment.");
		}

		// A code about to expire would likely be refused by the time it is typed, so wait for the next.
		var wait = TotpCode.GetWaitForFreshCode(key, _timeProvider.GetUtcNow());
		if (wait > TimeSpan.Zero)
		{
			await Task.Delay(wait + StepMargin, _timeProvider, cancellationToken);
		}

		return Reply(StatusCodes.Status200OK, TotpCode.Generate(key, _timeProvider.GetUtcNow()));
	}

	private ContentResult Reply(int statusCode, string text)
		=> new() { StatusCode = statusCode, Content = text, ContentType = "text/plain; charset=utf-8" };
}
