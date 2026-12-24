using System.Globalization;
using VibeSwarm.Client.Components.Common.Primitives;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Utilities;

namespace VibeSwarm.Client.Components.Swarm;

/// <summary>
/// How the swarm screens describe agents and log entries, shared by the overview card and the
/// run page so the two always say the same thing.
/// </summary>
public static class SwarmText
{
	private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

	/// <summary>Whether a working agent's own job is done and its work waits on a merge job.</summary>
	public static bool IsMerging(SwarmRunAgent agent) =>
		agent.Outcome == SwarmAgentOutcome.Working && agent.MergeJobId.HasValue && agent.JobStatus == JobStatus.Completed;

	/// <summary>Where a working agent stands: queued, what it is doing, or merging.</summary>
	public static string DescribeState(SwarmRunAgent agent)
	{
		if (IsMerging(agent))
		{
			return agent.MergeJobStatus switch
			{
				JobStatus.New or JobStatus.Pending => "Overlapped another agent's work · merge queued",
				JobStatus.Paused => "Its merge is waiting for your answer",
				JobStatus.Stalled => "Its merge stalled",
				_ => "Merging its work with another agent's"
			};
		}

		var state = agent.JobStatus switch
		{
			JobStatus.New or JobStatus.Pending => "Queued",
			JobStatus.Paused => "Waiting for your answer",
			JobStatus.Stalled => "Stalled",
			null => "Starting",
			_ when !string.IsNullOrWhiteSpace(agent.Activity) => agent.Activity!,
			_ => agent.IsPolish ? "Polishing" : "Working"
		};
		return string.IsNullOrWhiteSpace(agent.ActivityProgress) ? state : $"{state} ({agent.ActivityProgress})";
	}

	/// <summary>The job to open for an agent: the merge finishing its work while there is one.</summary>
	public static Guid? LinkedJobId(SwarmRunAgent agent) => IsMerging(agent) ? agent.MergeJobId : agent.JobId;

	public static string AgentIcon(SwarmRunAgent agent) => agent.Outcome switch
	{
		SwarmAgentOutcome.Working when IsMerging(agent) => "sign-merge-left",
		SwarmAgentOutcome.Working => agent.IsPolish ? "stars" : "cpu",
		SwarmAgentOutcome.Succeeded => agent.IsPolish ? "stars" : "check-circle",
		SwarmAgentOutcome.Failed => "x-circle",
		SwarmAgentOutcome.NoChange => "dash-circle",
		_ => "slash-circle"
	};

	public static Tone AgentTone(SwarmRunAgent agent) => agent.Outcome switch
	{
		SwarmAgentOutcome.Working => Tone.Primary,
		SwarmAgentOutcome.Succeeded => Tone.Success,
		SwarmAgentOutcome.Failed => Tone.Danger,
		_ => Tone.Faint
	};

	/// <summary>Why an agent's work didn't land, in a few words.</summary>
	public static string DescribeMiss(SwarmRunAgent agent) => agent.Outcome switch
	{
		SwarmAgentOutcome.Failed when agent.MergeJobId.HasValue => "Its merge failed; the work is still on its own branch",
		SwarmAgentOutcome.Failed => FirstLine(agent.Notice) ?? "Failed",
		SwarmAgentOutcome.NoChange => "Nothing needed changing",
		_ when agent.JobId == null => "Couldn't start",
		_ => "Cancelled or cut short by a usage limit"
	};

	/// <summary>
	/// A finished agent's facts: files changed, its commit, whether it had to merge, and how long it took.
	/// </summary>
	public static string DescribeLanded(SwarmRunAgent agent)
	{
		var parts = new List<string>();
		if (agent.ChangedFiles is int files and > 0)
		{
			parts.Add($"{files} file{(files == 1 ? "" : "s")}");
		}

		// A merged agent's own commit was made in its worktree; the branch has the merge's instead.
		if (!string.IsNullOrWhiteSpace(agent.CommitHash) && !agent.MergeJobId.HasValue)
		{
			parts.Add(agent.CommitHash[..Math.Min(7, agent.CommitHash.Length)]);
		}

		if (agent.MergeJobId.HasValue)
		{
			parts.Add("merged after overlapping");
		}

		if (Took(agent) is { } took)
		{
			parts.Add(took);
		}

		return string.Join(" · ", parts);
	}

	/// <summary>How long an agent took from starting to finish, or has been at it so far.</summary>
	public static string? Took(SwarmRunAgent agent, DateTime? nowUtc = null)
	{
		var from = agent.JobStartedAt ?? agent.StartedAt;
		var to = agent.FinishedAt ?? nowUtc;
		if (to is not DateTime end || end < from)
		{
			return null;
		}

		var span = end - from;
		return span.TotalMinutes < 1 ? "under a minute" : FormatSpan(span);
	}

	public static string FormatSpan(TimeSpan span) => span.TotalHours >= 1
		? $"{(int)span.TotalHours}h {span.Minutes}m"
		: $"{Math.Max(1, (int)Math.Round(span.TotalMinutes))} min";

	public static string Clock(DateTime utc) => utc.ToConfiguredTime().ToString("h:mm tt", Us);

	public static string EventLabel(SwarmEventKind kind) => kind switch
	{
		SwarmEventKind.Started => "Started",
		SwarmEventKind.Planning => "Planning",
		SwarmEventKind.Planned => "Planned",
		SwarmEventKind.PlannedNothing => "Nothing more to plan",
		SwarmEventKind.PlanFailed => "Planning failed",
		SwarmEventKind.LeadAsked => "Lead",
		SwarmEventKind.AgentStarted => "Agent started",
		SwarmEventKind.PolishStarted => "Polish started",
		SwarmEventKind.Landed => "Landed",
		SwarmEventKind.Failed => "Didn't land",
		SwarmEventKind.NoChange => "No change needed",
		SwarmEventKind.Interrupted => "Interrupted",
		SwarmEventKind.Overlapped => "Overlapped",
		SwarmEventKind.Waiting => "Waiting",
		SwarmEventKind.Paused => "Paused",
		SwarmEventKind.Resumed => "Resumed",
		SwarmEventKind.Stopping => "Stopping",
		SwarmEventKind.Finished => "Finished",
		_ => kind.ToString()
	};

	public static string EventIcon(SwarmEventKind kind) => kind switch
	{
		SwarmEventKind.Started => "hexagon",
		SwarmEventKind.Planning => "compass",
		SwarmEventKind.Planned => "list-check",
		SwarmEventKind.PlannedNothing => "check2-all",
		SwarmEventKind.PlanFailed => "exclamation-triangle",
		SwarmEventKind.LeadAsked => "person-badge",
		SwarmEventKind.AgentStarted => "cpu",
		SwarmEventKind.PolishStarted => "stars",
		SwarmEventKind.Landed => "check-circle",
		SwarmEventKind.Failed => "x-circle",
		SwarmEventKind.NoChange => "dash-circle",
		SwarmEventKind.Interrupted => "slash-circle",
		SwarmEventKind.Overlapped => "sign-merge-left",
		SwarmEventKind.Waiting => "hourglass-split",
		SwarmEventKind.Paused => "pause-circle",
		SwarmEventKind.Resumed => "play-circle",
		SwarmEventKind.Stopping => "stop-circle",
		SwarmEventKind.Finished => "flag",
		_ => "dot"
	};

	public static Tone EventTone(SwarmEventKind kind) => kind switch
	{
		SwarmEventKind.Landed or SwarmEventKind.Finished => Tone.Success,
		SwarmEventKind.Failed or SwarmEventKind.PlanFailed => Tone.Danger,
		SwarmEventKind.Overlapped or SwarmEventKind.Waiting => Tone.Attention,
		SwarmEventKind.AgentStarted or SwarmEventKind.PolishStarted or SwarmEventKind.Planning or SwarmEventKind.Planned => Tone.Primary,
		_ => Tone.Muted
	};

	public static string Plural(int count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";

	private static string? FirstLine(string? text) =>
		string.IsNullOrWhiteSpace(text)
			? null
			: text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
}
