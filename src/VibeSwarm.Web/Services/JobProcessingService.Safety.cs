using System.Collections.Concurrent;
using VibeSwarm.Shared.Data;
using VibeSwarm.Web.Safety;

namespace VibeSwarm.Web.Services;

public partial class JobProcessingService
{
	/// <summary>How long a held job waits before it looks again. Allowing or trusting starts it at once.</summary>
	private static readonly TimeSpan SafetyHoldRetryDelay = TimeSpan.FromMinutes(10);

	/// <summary>Thrown before the agent starts, when the project's code needs the user's attention first.</summary>
	private sealed class ProjectHeldException(string reason) : Exception(reason);

	/// <summary>
	/// Stops here when the synced checkout must not be worked on yet. Nothing has run and no usage
	/// is spent, so the job goes back to the queue rather than fail.
	/// </summary>
	private async Task EnsureProjectIsSafeAsync(Job job, CancellationToken cancellationToken)
	{
		if (job.Project == null || job.Project.IsTrusted)
		{
			return;
		}

		using var scope = _scopeFactory.CreateScope();
		var safety = scope.ServiceProvider.GetRequiredService<ProjectSafetyService>();
		if (await safety.FindHoldReasonAsync(job.ProjectId, cancellationToken) is { } reason)
		{
			throw new ProjectHeldException(reason);
		}
	}

	// Every job of a held project waits for the same thing, and looks again every few minutes.
	private readonly ConcurrentDictionary<Guid, string> _announcedHolds = new();

	/// <summary>Tells the user's devices once that a project's jobs wait for them, not once per job or try.</summary>
	private async Task AnnounceHoldAsync(Job job, string reason, CancellationToken cancellationToken)
	{
		if (_announcedHolds.TryGetValue(job.ProjectId, out var announced) && announced == reason)
		{
			return;
		}

		_announcedHolds[job.ProjectId] = reason;
		try
		{
			using var scope = _scopeFactory.CreateScope();
			if (scope.ServiceProvider.GetService<PushNotificationService>() is { } push)
			{
				await push.SendAsync(
					JobPushEvent.InputRequired,
					new PushMessage($"{job.Project?.Name}: jobs are waiting for you", PushNotificationService.Truncate(reason[ProjectSafetyService.HoldPrefix.Length..], 200),
						$"/projects/{job.ProjectId}", $"project-held-{job.ProjectId}", Urgent: true),
					cancellationToken);
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			_logger.LogWarning(ex, "Couldn't send a notification that project {ProjectId} is held", job.ProjectId);
		}
	}

	/// <summary>
	/// The last check before a job's work is committed: whether files it changed look like malware.
	/// Returns false, and records why, if so; the changes stay in the working tree.
	/// </summary>
	private async Task<bool> VerifyWorkIsSafeAsync(Job job, string workingDirectory, CancellationToken cancellationToken)
	{
		if (job.Project == null || job.Project.IsTrusted)
		{
			return true;
		}

		using var scope = _scopeFactory.CreateScope();
		var safety = scope.ServiceProvider.GetRequiredService<ProjectSafetyService>();
		if (await safety.CheckWorkAsync(job.ProjectId, workingDirectory, job.GitCommitBefore, cancellationToken) is not { } problem)
		{
			return true;
		}

		job.BuildVerified = false;
		job.BuildOutput = problem;
		return false;
	}
}
