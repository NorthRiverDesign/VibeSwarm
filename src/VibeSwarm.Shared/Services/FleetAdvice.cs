using VibeSwarm.Shared.Models;

namespace VibeSwarm.Shared.Services;

/// <summary>What a project needs most right now, in the order the fleet overview lists them.</summary>
public enum FleetAdviceKind
{
	NeedsAnswer = 0,
	LastJobFailed = 1,
	Suggestions = 2,
	Swarming = 3,
	Busy = 4,
	IdeasReady = 5,
	AskLead = 6,
	Idle = 7
}

public sealed record FleetAdviceLine(FleetAdviceKind Kind, string Text, bool NeedsAttention);

/// <summary>
/// Turns a project's state into one line: what is going on there, or what to do next. Things that
/// need the owner come first, then work under way, then work waiting to be started.
/// </summary>
public static class FleetAdvice
{
	/// <summary>How old the Lead's last report may get before the overview suggests asking again.</summary>
	public static readonly TimeSpan LeadReviewStaleAfter = TimeSpan.FromDays(7);

	public static FleetAdviceLine Describe(FleetProject project, DateTime utcNow)
	{
		ArgumentNullException.ThrowIfNull(project);

		if (project.WaitingForInput > 0)
		{
			return new(FleetAdviceKind.NeedsAnswer,
				project.WaitingForInput == 1 ? "A job is waiting for your answer" : $"{project.WaitingForInput} jobs are waiting for your answer",
				true);
		}

		var busy = project.RunningJobs + project.QueuedJobs > 0;
		if (!busy && project.LastJobFailedChecks)
		{
			return new(FleetAdviceKind.LastJobFailed, $"The last job failed its checks: {project.LastJobTitle}", true);
		}

		if (!busy && project.LastJobStatus == Data.JobStatus.Failed)
		{
			return new(FleetAdviceKind.LastJobFailed, $"The last job failed: {project.LastJobTitle}", true);
		}

		if (project.Suggestions > 0)
		{
			return new(FleetAdviceKind.Suggestions,
				$"{Count(project.Suggestions, "Lead suggestion")} to approve",
				true);
		}

		if (project.SwarmRunId.HasValue)
		{
			return new(FleetAdviceKind.Swarming,
				project.SwarmAgentsWorking > 0 ? $"Swarming: {Count(project.SwarmAgentsWorking, "agent")} working" : "Swarming",
				false);
		}

		if (busy)
		{
			var parts = new List<string>();
			if (project.RunningJobs > 0)
			{
				parts.Add($"{project.RunningJobs} running");
			}

			if (project.QueuedJobs > 0)
			{
				parts.Add($"{project.QueuedJobs} queued");
			}

			var mode = project.AutoPilotActive ? "Auto-pilot: " : project.IdeasProcessingActive ? "Working through ideas: " : "";
			return new(FleetAdviceKind.Busy, mode + string.Join(" · ", parts), false);
		}

		if (project.ReadyIdeas > 0)
		{
			return new(FleetAdviceKind.IdeasReady, $"{Count(project.ReadyIdeas, "idea")} ready to swarm", false);
		}

		if (project.LeadReviewRunning)
		{
			return new(FleetAdviceKind.AskLead, "The Lead is looking for what to do next", false);
		}

		if (project.LeadConfigured && (project.LastLeadReviewAt is not DateTime reviewed || utcNow - reviewed > LeadReviewStaleAfter))
		{
			return new(FleetAdviceKind.AskLead, "Ask the Lead what's next", false);
		}

		return new(FleetAdviceKind.Idle, "Nothing queued", false);
	}

	private static string Count(int count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";
}
