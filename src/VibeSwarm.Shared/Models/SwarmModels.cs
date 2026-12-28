using System.ComponentModel.DataAnnotations;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Providers;

namespace VibeSwarm.Shared.Models;

/// <summary>What the owner asks for when starting a swarm.</summary>
public sealed class SwarmRunRequest
{
	[MaxLength(SwarmLimits.MaxProjects)]
	public List<Guid> ProjectIds { get; set; } = [];

	[StringLength(SwarmLimits.NameMaxLength)]
	public string? Name { get; set; }

	[StringLength(SwarmLimits.GoalMaxLength)]
	public string? Goal { get; set; }

	[Range(SwarmLimits.MinAgentsPerProject, SwarmLimits.MaxAgentsPerProject)]
	public int AgentsPerProject { get; set; } = SwarmLimits.DefaultAgentsPerProject;

	[Range(SwarmLimits.MinMaxAgents, SwarmLimits.MaxMaxAgents)]
	public int MaxAgents { get; set; } = SwarmLimits.DefaultMaxAgents;

	[Range(SwarmLimits.MinUsageCeilingPercent, SwarmLimits.MaxUsageCeilingPercent)]
	public int? UsageCeilingPercent { get; set; } = SwarmLimits.DefaultUsageCeilingPercent;

	[Range(SwarmLimits.MinConsecutiveFailures, SwarmLimits.MaxConsecutiveFailuresLimit)]
	public int MaxConsecutiveFailures { get; set; } = SwarmLimits.DefaultMaxConsecutiveFailures;

	public SwarmRefillMode Refill { get; set; } = SwarmRefillMode.ProviderPlans;

	[Range(SwarmLimits.MinPolishEvery, SwarmLimits.MaxPolishEvery)]
	public int PolishEvery { get; set; } = SwarmLimits.DefaultPolishEvery;

	public Guid? ProfileId { get; set; }
}

/// <summary>Everything the Swarm page shows: the swarms, every project's state and usage.</summary>
public sealed class SwarmOverview
{
	public List<SwarmRun> ActiveRuns { get; set; } = [];
	public List<SwarmRun> RecentRuns { get; set; } = [];
	public List<FleetProject> Projects { get; set; } = [];
	public List<SwarmUsageLine> Usage { get; set; } = [];

	/// <summary>How many jobs the queue runs at once, whatever a swarm asks for.</summary>
	public int MaxConcurrentJobs { get; set; }
}

/// <summary>
/// Everything one swarm's page shows: the run with every agent and what it did, the ideas it takes
/// next (or left unbuilt), and its log of decisions.
/// </summary>
public sealed class SwarmRunDetail
{
	public SwarmRun Run { get; set; } = new();

	/// <summary>
	/// Approved ideas in the run's projects that no agent has taken yet, in the order the swarm takes
	/// them. Once the run has finished, the ones it left in the backlog.
	/// </summary>
	public List<SwarmQueuedIdea> UpNext { get; set; } = [];

	/// <summary>The run's log, newest first. Rebuilt from its agents for a run older than the log.</summary>
	public List<SwarmRunEvent> Events { get; set; } = [];
}

public sealed class SwarmQueuedIdea
{
	public Guid IdeaId { get; set; }
	public Guid ProjectId { get; set; }
	public string? ProjectName { get; set; }
	public string Title { get; set; } = string.Empty;
}

/// <summary>One project as the fleet overview sees it.</summary>
public sealed class FleetProject
{
	public Guid ProjectId { get; set; }
	public string Name { get; set; } = string.Empty;

	public int RunningJobs { get; set; }
	public int QueuedJobs { get; set; }

	/// <summary>Jobs paused on a question for the owner.</summary>
	public int WaitingForInput { get; set; }

	/// <summary>Approved ideas no job has taken yet.</summary>
	public int ReadyIdeas { get; set; }

	/// <summary>Lead suggestions waiting for approval.</summary>
	public int Suggestions { get; set; }

	public Guid? LastJobId { get; set; }
	public string? LastJobTitle { get; set; }
	public JobStatus? LastJobStatus { get; set; }

	/// <summary>Whether the last job finished but failed its build or test checks.</summary>
	public bool LastJobFailedChecks { get; set; }

	public DateTime? LastActivityAt { get; set; }

	public bool LeadConfigured { get; set; }
	public bool LeadReviewRunning { get; set; }
	public DateTime? LastLeadReviewAt { get; set; }

	/// <summary>The first line of the Lead's latest report.</summary>
	public string? LeadHeadline { get; set; }

	public bool AutoPilotActive { get; set; }
	public bool IdeasProcessingActive { get; set; }

	/// <summary>The active swarm this project is part of, if any.</summary>
	public Guid? SwarmRunId { get; set; }

	public int SwarmAgentsWorking { get; set; }
}

/// <summary>The fullest usage window of one provider.</summary>
public sealed class SwarmUsageLine
{
	public Guid ProviderId { get; set; }
	public string ProviderName { get; set; } = string.Empty;
	public ProviderType ProviderType { get; set; }
	public int PercentUsed { get; set; }
	public string WindowLabel { get; set; } = string.Empty;
	public DateTime? ResetsAt { get; set; }
	public bool IsLimitReached { get; set; }

	/// <summary>How much of this window one agent has used lately, when known.</summary>
	public int? PercentPerAgent { get; set; }

	/// <summary>When the figures were last read or reported.</summary>
	public DateTime? UpdatedAt { get; set; }

	/// <summary>Agents of active swarms working on this provider now.</summary>
	public int AgentsWorking { get; set; }
}
