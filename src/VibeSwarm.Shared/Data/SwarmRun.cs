using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace VibeSwarm.Shared.Data;

public enum SwarmRunStatus
{
	/// <summary>Starting agents as slots, budget and usage allow.</summary>
	Running = 0,

	/// <summary>Starts no new agents; the ones already working finish.</summary>
	Paused = 1,

	/// <summary>Stop asked for: waiting for the agents already working to finish.</summary>
	Stopping = 2,

	/// <summary>Ran out of work or used its agent budget.</summary>
	Completed = 3,

	/// <summary>Stopped by the owner or by a guardrail, such as failures in a row.</summary>
	Stopped = 4
}

/// <summary>Where a swarm gets more work once a project's approved ideas run out.</summary>
public enum SwarmRefillMode
{
	/// <summary>The project's coding provider plans the next few changes, which run without asking.</summary>
	ProviderPlans = 0,

	/// <summary>The project's Lead suggests more, which wait for the owner's approval.</summary>
	LeadSuggests = 1,

	/// <summary>Nothing: the swarm finishes once the backlog is done.</summary>
	BacklogOnly = 2
}

public enum SwarmAgentOutcome
{
	Working = 0,
	Succeeded = 1,
	Failed = 2,

	/// <summary>Finished without changing anything. Neither a success nor a failure.</summary>
	NoChange = 3,

	/// <summary>Cancelled, or cut short by a usage limit: says nothing about the idea.</summary>
	Interrupted = 4
}

/// <summary>
/// A swarm: many small agents working through the idea backlogs of one or more projects at once,
/// within a budget. It starts each agent from an approved idea, a few per project at a time, holds
/// new ones while usage is high, and stops itself when agents keep failing.
/// </summary>
public class SwarmRun
{
	public Guid Id { get; set; } = Guid.NewGuid();

	[StringLength(SwarmLimits.NameMaxLength)]
	public string Name { get; set; } = string.Empty;

	/// <summary>
	/// What the swarm should accomplish. New work is planned toward it, and a project is done once
	/// its planner finds nothing left to do for it. Empty keeps improving the projects.
	/// </summary>
	[StringLength(SwarmLimits.GoalMaxLength)]
	public string? Goal { get; set; }

	public SwarmRunStatus Status { get; set; } = SwarmRunStatus.Running;

	#region Budget

	/// <summary>How many agents may work in one project at the same time.</summary>
	public int AgentsPerProject { get; set; } = SwarmLimits.DefaultAgentsPerProject;

	/// <summary>How many agents the swarm may start in all, across its projects.</summary>
	public int MaxAgents { get; set; } = SwarmLimits.DefaultMaxAgents;

	/// <summary>
	/// No new agent starts while a provider's session or weekly limit is at least this full.
	/// Null leaves it to each provider's own pause threshold.
	/// </summary>
	public int? UsageCeilingPercent { get; set; } = SwarmLimits.DefaultUsageCeilingPercent;

	/// <summary>The swarm stops after this many agents fail in a row.</summary>
	public int MaxConsecutiveFailures { get; set; } = SwarmLimits.DefaultMaxConsecutiveFailures;

	/// <summary>Where more work comes from once a project's approved ideas run out.</summary>
	public SwarmRefillMode Refill { get; set; } = SwarmRefillMode.ProviderPlans;

	/// <summary>
	/// After this many changes land in a project, the next agent there polishes them before new work
	/// starts. 0 = never.
	/// </summary>
	public int PolishEvery { get; set; } = SwarmLimits.DefaultPolishEvery;

	/// <summary>The profile agents run on. Null runs each project's own.</summary>
	public Guid? ProfileId { get; set; }

	#endregion

	#region Progress

	public int AgentsStarted { get; set; }
	public int AgentsSucceeded { get; set; }
	public int AgentsFailed { get; set; }
	public int ConsecutiveFailures { get; set; }

	/// <summary>What the swarm's agents have used so far, as their runs reported it.</summary>
	public long InputTokens { get; set; }

	public long OutputTokens { get; set; }

	/// <summary>The providers' own cost estimate; a subscription doesn't bill it.</summary>
	public decimal CostUsd { get; set; }

	public int PremiumRequests { get; set; }

	/// <summary>What the swarm is waiting for right now, such as a usage limit. Null while working.</summary>
	[StringLength(SwarmLimits.MessageMaxLength)]
	public string? StatusMessage { get; set; }

	[StringLength(SwarmLimits.MessageMaxLength)]
	public string? StopReason { get; set; }

	#endregion

	public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
	public DateTime? FinishedAt { get; set; }

	public List<SwarmRunProject> Projects { get; set; } = [];
	public List<SwarmRunAgent> Agents { get; set; } = [];

	/// <summary>Agents working now, for status responses.</summary>
	[NotMapped]
	public int AgentsWorking => Agents.Count(agent => agent.Outcome == SwarmAgentOutcome.Working);

	[NotMapped]
	public bool IsActive => Status is SwarmRunStatus.Running or SwarmRunStatus.Paused or SwarmRunStatus.Stopping;
}

/// <summary>One project in a swarm.</summary>
public class SwarmRunProject
{
	public Guid Id { get; set; } = Guid.NewGuid();
	public Guid SwarmRunId { get; set; }
	public Guid ProjectId { get; set; }
	public Project? Project { get; set; }

	/// <summary>
	/// The swarm id its agents share when more than one works in the project at once, so each gets a
	/// worktree of its own and their work is combined on the branch.
	/// </summary>
	public Guid AgentGroupId { get; set; } = Guid.NewGuid();

	/// <summary>When the swarm asked this project's Lead for more ideas. It asks once.</summary>
	public DateTime? LeadAskedAt { get; set; }

	/// <summary>How many times the provider planned more work here.</summary>
	public int PlanningRounds { get; set; }

	/// <summary>Planning rounds in a row that found nothing new. Enough of them and the project is done.</summary>
	public int PlanMisses { get; set; }

	/// <summary>
	/// Planning rounds in a row that failed (the provider errored or was unreachable). Unlike a miss,
	/// a failure says nothing about the goal: the swarm backs off and, after a few, stops with the error.
	/// </summary>
	public int PlanFailures { get; set; }

	public DateTime? LastPlannedAt { get; set; }

	/// <summary>Changes landed since the last polish pass here.</summary>
	public int ChangesSincePolish { get; set; }

	/// <summary>Nothing more to do here in this swarm: the goal looks met or the ideas ran out.</summary>
	public bool IsDone { get; set; }

	/// <summary>Why no agent is starting here right now, if something holds it.</summary>
	[StringLength(SwarmLimits.MessageMaxLength)]
	public string? Note { get; set; }

	[NotMapped]
	public string? ProjectName { get; set; }
}

/// <summary>One agent a swarm started: the idea it took and how its job ended.</summary>
public class SwarmRunAgent
{
	public Guid Id { get; set; } = Guid.NewGuid();
	public Guid SwarmRunId { get; set; }
	public Guid ProjectId { get; set; }

	/// <summary>Null when the job couldn't be created, or was deleted since.</summary>
	public Guid? JobId { get; set; }

	/// <summary>The idea it worked on. Each idea gets one attempt per swarm.</summary>
	public Guid? IdeaId { get; set; }

	[StringLength(SwarmLimits.TitleMaxLength)]
	public string Title { get; set; } = string.Empty;

	public SwarmAgentOutcome Outcome { get; set; } = SwarmAgentOutcome.Working;

	/// <summary>A polish pass over the changes before it, rather than new work.</summary>
	public bool IsPolish { get; set; }

	public DateTime StartedAt { get; set; } = DateTime.UtcNow;
	public DateTime? FinishedAt { get; set; }

	/// <summary>For status responses: the project's name.</summary>
	[NotMapped]
	public string? ProjectName { get; set; }

	/// <summary>For status responses: where the agent's job stands, such as queued or running.</summary>
	[NotMapped]
	public JobStatus? JobStatus { get; set; }

	/// <summary>For status responses: what a running agent is doing right now, such as "Running tests…".</summary>
	[NotMapped]
	public string? Activity { get; set; }

	/// <summary>For status responses: how far through its steps a running agent is, such as "3 of 5".</summary>
	[NotMapped]
	public string? ActivityProgress { get; set; }

	/// <summary>For the run page: when the agent's job started running, as opposed to being queued.</summary>
	[NotMapped]
	public DateTime? JobStartedAt { get; set; }

	/// <summary>For the run page: the agent's own one-line summary of what it changed.</summary>
	[NotMapped]
	public string? Summary { get; set; }

	[NotMapped]
	public string? CommitHash { get; set; }

	[NotMapped]
	public int? ChangedFiles { get; set; }

	/// <summary>For the run page: why the job failed, or what it noted, such as work kept on a branch.</summary>
	[NotMapped]
	public string? Notice { get; set; }

	/// <summary>
	/// The job merging this agent's work in, when it overlapped work another agent landed first.
	/// The agent counts as working until that merge ends, and its outcome is the merge's.
	/// </summary>
	[NotMapped]
	public Guid? MergeJobId { get; set; }

	[NotMapped]
	public JobStatus? MergeJobStatus { get; set; }
}

public enum SwarmEventKind
{
	Started = 0,
	Planning = 1,
	Planned = 2,
	PlannedNothing = 3,
	PlanFailed = 4,
	LeadAsked = 5,
	AgentStarted = 6,
	PolishStarted = 7,
	Landed = 8,
	Failed = 9,
	NoChange = 10,
	Interrupted = 11,

	/// <summary>An agent's work overlapped work that landed first; a merge job combines the two.</summary>
	Overlapped = 12,
	Waiting = 13,
	Paused = 14,
	Resumed = 15,
	Stopping = 16,
	Finished = 17
}

/// <summary>
/// One step in a swarm's log: a decision it made (planned these changes, gave this idea to an
/// agent, held new agents for usage) or something that happened to its agents (landed, failed,
/// overlapped another agent's work). The run page reads it as the swarm's story.
/// </summary>
public class SwarmRunEvent
{
	public Guid Id { get; set; } = Guid.NewGuid();
	public Guid SwarmRunId { get; set; }

	/// <summary>The project it happened in, if it concerns one.</summary>
	public Guid? ProjectId { get; set; }

	/// <summary>The job it concerns, if any, so the log links to it.</summary>
	public Guid? JobId { get; set; }

	public SwarmEventKind Kind { get; set; }

	[StringLength(SwarmLimits.MessageMaxLength)]
	public string Message { get; set; } = string.Empty;

	/// <summary>More lines, such as the titles of the changes a planning round came up with.</summary>
	[StringLength(SwarmLimits.EventDetailMaxLength)]
	public string? Detail { get; set; }

	public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

	[NotMapped]
	public string? ProjectName { get; set; }
}

public static class SwarmLimits
{
	public const int NameMaxLength = 200;
	public const int MessageMaxLength = 500;
	public const int TitleMaxLength = 300;
	public const int GoalMaxLength = 2000;
	public const int EventDetailMaxLength = 2000;

	/// <summary>Log entries the run page shows, newest first.</summary>
	public const int MaxEventsShown = 200;

	public const int MinPolishEvery = 0;
	public const int MaxPolishEvery = 20;
	public const int DefaultPolishEvery = 3;

	/// <summary>Planning rounds in a row that find nothing new before a project counts as done.</summary>
	public const int MaxPlanMisses = 2;

	/// <summary>Failed planning rounds in a row before a project stops planning, with the error shown.</summary>
	public const int MaxPlanFailures = 3;

	public const int MinAgentsPerProject = 1;
	public const int MaxAgentsPerProject = 6;
	public const int DefaultAgentsPerProject = 2;

	public const int MinMaxAgents = 1;
	public const int MaxMaxAgents = 200;
	public const int DefaultMaxAgents = 12;

	public const int MinUsageCeilingPercent = 20;
	public const int MaxUsageCeilingPercent = 100;
	public const int DefaultUsageCeilingPercent = 80;

	public const int MinConsecutiveFailures = 1;
	public const int MaxConsecutiveFailuresLimit = 20;
	public const int DefaultMaxConsecutiveFailures = 3;

	public const int MaxProjects = 50;
}
