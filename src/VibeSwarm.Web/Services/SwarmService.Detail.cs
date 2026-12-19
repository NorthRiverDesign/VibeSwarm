using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.VersionControl;

namespace VibeSwarm.Web.Services;

/// <summary>
/// The swarm's log, the run page, and how agents learn about each other: the brief each one gets
/// and the merge jobs that finish the work of one whose changes overlapped another's.
/// </summary>
public sealed partial class SwarmService
{
	/// <summary>Ideas the run page lists as next up, or as left in the backlog.</summary>
	private const int MaxQueuedIdeasShown = 30;

	private const int NoticeLength = 300;

	#region Run page

	public async Task<SwarmRunDetail?> GetDetailAsync(Guid runId, CancellationToken cancellationToken = default)
	{
		var run = await _db.SwarmRuns.AsNoTracking()
			.Include(r => r.Projects)
			.Include(r => r.Agents)
			.AsSplitQuery()
			.FirstOrDefaultAsync(r => r.Id == runId, cancellationToken);
		if (run == null)
		{
			return null;
		}

		await FillRunDetailsAsync([run], cancellationToken, everyAgent: true);

		var events = await _db.SwarmRunEvents.AsNoTracking()
			.Where(e => e.SwarmRunId == runId)
			.OrderByDescending(e => e.CreatedAt)
			.Take(SwarmLimits.MaxEventsShown)
			.ToListAsync(cancellationToken);
		if (events.Count == 0)
		{
			events = RebuildLog(run);
		}

		var names = run.Projects.ToDictionary(p => p.ProjectId, p => p.ProjectName);
		foreach (var entry in events)
		{
			entry.ProjectName = entry.ProjectId is Guid projectId ? names.GetValueOrDefault(projectId) : null;
		}

		return new SwarmRunDetail
		{
			Run = run,
			UpNext = await GetUpNextAsync(run, names, cancellationToken),
			Events = events
		};
	}

	/// <summary>
	/// Approved ideas in the run's projects no agent of it has taken, in the order it takes them.
	/// For a finished run, the ones it left behind: ideas added since aren't its leftovers.
	/// </summary>
	private async Task<List<SwarmQueuedIdea>> GetUpNextAsync(SwarmRun run, IReadOnlyDictionary<Guid, string?> names, CancellationToken cancellationToken)
	{
		var projectIds = run.Projects.Select(p => p.ProjectId).ToList();
		var attempted = run.Agents.Where(a => a.IdeaId.HasValue).Select(a => a.IdeaId!.Value).ToHashSet();
		var finishedAt = run.IsActive ? null : run.FinishedAt;
		var ideas = await _db.Ideas.AsNoTracking()
			.Where(i => projectIds.Contains(i.ProjectId) && i.JobId == null && !i.IsProcessing
				&& (finishedAt == null || i.CreatedAt <= finishedAt))
			.OrderBy(i => i.SortOrder)
			.ThenBy(i => i.CreatedAt)
			.Select(i => new { i.Id, i.ProjectId, i.Description })
			.Take(MaxQueuedIdeasShown + attempted.Count)
			.ToListAsync(cancellationToken);
		return ideas
			.Where(i => !attempted.Contains(i.Id))
			.Take(MaxQueuedIdeasShown)
			.Select(i => new SwarmQueuedIdea
			{
				IdeaId = i.Id,
				ProjectId = i.ProjectId,
				ProjectName = names.GetValueOrDefault(i.ProjectId),
				Title = AutoPilotPrompts.Shorten(i.Description)
			})
			.ToList();
	}

	/// <summary>
	/// A run older than the log, told from what its agents and their merges did, so its page still
	/// reads as a story. Planning rounds and holds weren't recorded then, so they are missing.
	/// </summary>
	internal static List<SwarmRunEvent> RebuildLog(SwarmRun run)
	{
		var events = new List<SwarmRunEvent>();
		void Add(DateTime at, SwarmEventKind kind, string message, Guid? projectId = null, Guid? jobId = null, string? detail = null)
		{
			var entry = NewEvent(run.Id, kind, message, projectId, jobId, detail);
			entry.CreatedAt = at;
			events.Add(entry);
		}

		Add(run.CreatedAt, SwarmEventKind.Started, DescribeSetup(run, run.Projects.Count));
		foreach (var agent in run.Agents)
		{
			Add(agent.StartedAt, agent.IsPolish ? SwarmEventKind.PolishStarted : SwarmEventKind.AgentStarted, agent.Title, agent.ProjectId, agent.JobId);
			if (agent.Outcome == SwarmAgentOutcome.Working || agent.FinishedAt is not DateTime finished)
			{
				continue;
			}

			if (agent.MergeJobId is Guid mergeJobId)
			{
				Add(finished, SwarmEventKind.Overlapped, agent.Title, agent.ProjectId, mergeJobId,
					"Its changes overlapped work another agent landed first, so a merge job combined the two.");
			}

			var kind = agent.Outcome switch
			{
				SwarmAgentOutcome.Succeeded => SwarmEventKind.Landed,
				SwarmAgentOutcome.Failed => SwarmEventKind.Failed,
				SwarmAgentOutcome.NoChange => SwarmEventKind.NoChange,
				_ => SwarmEventKind.Interrupted
			};
			var message = kind == SwarmEventKind.Landed && !string.IsNullOrWhiteSpace(agent.Summary) ? agent.Summary : agent.Title;
			Add(finished, kind, message, agent.ProjectId, agent.JobId, kind == SwarmEventKind.Landed ? null : FirstLine(agent.Notice));
		}

		if (!run.IsActive && run.FinishedAt is DateTime runFinished)
		{
			var failed = run.AgentsFailed > 0 ? $", {run.AgentsFailed} failed" : "";
			Add(runFinished, SwarmEventKind.Finished, $"{run.AgentsSucceeded} landed{failed}. {run.StopReason}".TrimEnd());
		}

		// Newest first; of two at the same moment, the one that happened second comes first.
		return events.OrderBy(e => e.CreatedAt).Reverse().ToList();
	}

	#endregion

	#region Log

	private void LogEvent(SwarmRun run, SwarmEventKind kind, string message, Guid? projectId = null, Guid? jobId = null, string? detail = null) =>
		_db.SwarmRunEvents.Add(NewEvent(run.Id, kind, message, projectId, jobId, detail));

	internal static SwarmRunEvent NewEvent(Guid runId, SwarmEventKind kind, string message, Guid? projectId = null, Guid? jobId = null, string? detail = null) => new()
	{
		SwarmRunId = runId,
		Kind = kind,
		Message = Truncate(string.IsNullOrWhiteSpace(message) ? kind.ToString() : message.Trim(), SwarmLimits.MessageMaxLength),
		Detail = string.IsNullOrWhiteSpace(detail) ? null : Truncate(detail.Trim(), SwarmLimits.EventDetailMaxLength),
		ProjectId = projectId,
		JobId = jobId,
		CreatedAt = DateTime.UtcNow
	};

	/// <summary>Whether two notes describe the same hold, figures aside: "85% used" and "86% used" are one wait.</summary>
	internal static bool IsSameHold(string? previous, string next) =>
		previous != null && Figures().Replace(previous, "#") == Figures().Replace(next, "#");

	[GeneratedRegex(@"\d+")]
	private static partial Regex Figures();

	#endregion

	#region Teamwork

	/// <summary>
	/// What a new agent in the project is told: the goal, its teammates' work (those working and
	/// <paramref name="startingWith"/>, which start in the same breath) and what already landed.
	/// </summary>
	private static string BuildAgentBrief(SwarmRun run, Guid projectId, IReadOnlyList<string> startingWith)
	{
		var agents = run.Agents.Where(a => a.ProjectId == projectId && !a.IsPolish).ToList();
		var teammates = agents
			.Where(a => a.Outcome == SwarmAgentOutcome.Working)
			.OrderBy(a => a.StartedAt)
			.Select(a => a.Title)
			.Concat(startingWith)
			.ToList();
		var landed = agents
			.Where(a => a.Outcome == SwarmAgentOutcome.Succeeded)
			.OrderByDescending(a => a.FinishedAt)
			.Select(a => a.Title)
			.ToList();
		return SwarmPrompts.BuildAgentBrief(run.Goal, teammates, landed);
	}

	internal sealed record MergeJob(Guid Id, JobStatus Status, bool? BuildVerified, DateTime? CompletedAt);

	/// <summary>
	/// The jobs merging agents' overlapping work in, by the agent job each one finishes. A merge
	/// names its agent's job as its parent; older ones only through the branch they merge, which
	/// starts with the agent job's short id.
	/// </summary>
	private async Task<Dictionary<Guid, MergeJob>> LoadMergeJobsAsync(SwarmRun run, IReadOnlyCollection<Guid> memberJobIds, CancellationToken cancellationToken)
	{
		if (memberJobIds.Count == 0)
		{
			return [];
		}

		var projectIds = run.Projects.Select(p => p.ProjectId).ToList();
		var since = run.CreatedAt;
		var candidates = await _db.Jobs.AsNoTracking()
			.Where(j => projectIds.Contains(j.ProjectId) && j.MergeFromBranch != null && j.CreatedAt >= since)
			.Select(j => new { j.Id, j.ParentJobId, j.MergeFromBranch, j.Status, j.BuildVerified, j.CompletedAt, j.CreatedAt })
			.ToListAsync(cancellationToken);
		if (candidates.Count == 0)
		{
			return [];
		}

		var members = memberJobIds.ToHashSet();
		var byBranch = memberJobIds.ToDictionary(id => $"{SwarmWorktrees.BranchPrefix}{id.ToString("N")[..8]}-", id => id);
		var merges = new Dictionary<Guid, MergeJob>();
		foreach (var job in candidates.OrderBy(j => j.CreatedAt))
		{
			Guid? memberJobId = job.ParentJobId is Guid parent && members.Contains(parent) ? parent : null;
			if (memberJobId == null && job.MergeFromBranch!.StartsWith(SwarmWorktrees.BranchPrefix, StringComparison.Ordinal))
			{
				memberJobId = byBranch.FirstOrDefault(entry => job.MergeFromBranch.StartsWith(entry.Key, StringComparison.Ordinal)).Value;
				memberJobId = memberJobId == Guid.Empty ? null : memberJobId;
			}

			if (memberJobId is Guid id)
			{
				// A later merge of the same work (a retry) supersedes the earlier one.
				merges[id] = new MergeJob(job.Id, job.Status, job.BuildVerified, job.CompletedAt);
			}
		}

		return merges;
	}

	#endregion
}
