using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Validation;

namespace VibeSwarm.Shared.Models;

public sealed class IdeaProcessingOptions
{
	public AutoCommitMode AutoCommitMode { get; set; } = AutoCommitMode.Off;

	/// <summary>The profile the idea's job runs on. Null runs it on the project's Build profile.</summary>
	public Guid? ProfileId { get; set; }

	/// <summary>A provider named instead of a profile, by an older client.</summary>
	public Guid? ProviderId { get; set; }

	[StringLength(ValidationLimits.JobScheduleModelIdMaxLength)]
	public string? ModelId { get; set; }

	/// <summary>
	/// The auto-pilot loop the job is created for. Set on the server only, so the job is saved
	/// already linked instead of being patched after it may have started.
	/// </summary>
	[JsonIgnore]
	public Guid? IterationLoopId { get; set; }

	/// <summary>Swarm id for the job, so agents of one swarm in one project work side by side.</summary>
	[JsonIgnore]
	public Guid? SwarmId { get; set; }

	/// <summary>
	/// More instructions added after the idea's prompt, such as a swarm's brief on the goal and what
	/// the other agents are doing. Set on the server only.
	/// </summary>
	[JsonIgnore]
	public string? PromptAppendix { get; set; }

	/// <summary>Replaces the project's commit mode for the job. Set on the server only.</summary>
	[JsonIgnore]
	public AutoCommitMode? CommitModeOverride { get; set; }
}
