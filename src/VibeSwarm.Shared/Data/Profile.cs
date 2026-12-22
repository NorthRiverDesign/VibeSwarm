using System.ComponentModel.DataAnnotations;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Validation;

namespace VibeSwarm.Shared.Data;

/// <summary>
/// A named combination of a coding provider, a model and a reasoning level, picked wherever a job,
/// a planner, a reviewer or the Lead needs one. A setting that links a profile copies its values,
/// and saving the profile writes the new values through to every link. Every setting that runs
/// on a provider links one, so the app never shows a bare provider, model and reasoning.
/// </summary>
public class Profile
{
	public Guid Id { get; set; }

	[Required]
	[StringLength(ValidationLimits.ProfileNameMaxLength, MinimumLength = 1)]
	public string Name { get; set; } = string.Empty;

	[StringLength(ValidationLimits.ProfileDescriptionMaxLength)]
	public string? Description { get; set; }

	/// <summary>The coding provider the profile runs on. Exactly one of this and <see cref="InferenceProviderId"/> is set.</summary>
	public Guid? ProviderId { get; set; }

	public Provider? Provider { get; set; }

	/// <summary>
	/// The inference provider the profile runs on, such as Grok. An inference profile only
	/// answers questions: it can review a diff or help a job, but never run one.
	/// </summary>
	public Guid? InferenceProviderId { get; set; }

	public InferenceProvider? InferenceProvider { get; set; }

	/// <summary>The model to run. Null uses the provider's default.</summary>
	[StringLength(ValidationLimits.ProjectPlanningModelIdMaxLength)]
	public string? ModelId { get; set; }

	/// <summary>The reasoning level to run at. Null uses the provider's default; inference profiles have none.</summary>
	[StringLength(ValidationLimits.ReasoningEffortMaxLength)]
	public string? ReasoningEffort { get; set; }

	/// <summary>
	/// Marks the provider's default profile. Every provider has exactly one: it is created with
	/// the provider, on its default model and reasoning, and any other profile on the provider
	/// can take its place.
	/// </summary>
	public bool IsProviderDefault { get; set; }

	public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

	public DateTime? UpdatedAt { get; set; }
}
