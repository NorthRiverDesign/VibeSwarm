using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using VibeSwarm.Shared.Validation;

namespace VibeSwarm.Shared.Data;

/// <summary>
/// A repository a project works on besides its own folder. <see cref="Project.WorkingPath"/> is
/// always the first one, so every project has at least one, and only the others are stored here.
/// </summary>
public class ProjectRepository
{
	/// <summary>How many repositories a project can have besides its own folder.</summary>
	public const int MaxPerProject = 9;

	public Guid Id { get; set; }

	public Guid ProjectId { get; set; }

	[JsonIgnore]
	public Project? Project { get; set; }

	/// <summary>What jobs and diffs call it; the folder's name unless the user picked another.</summary>
	[StringLength(ValidationLimits.ProjectRepositoryNameMaxLength)]
	public string Name { get; set; } = string.Empty;

	/// <summary>The checkout's folder on this host.</summary>
	[Required]
	[StringLength(ValidationLimits.ProjectWorkingPathMaxLength, MinimumLength = 1)]
	public string Path { get; set; } = string.Empty;

	/// <summary>The repository on GitHub as "owner/repo". A folder that doesn't exist yet is cloned from it.</summary>
	[StringLength(ValidationLimits.ProjectGitHubRepositoryMaxLength)]
	public string? GitHubRepository { get; set; }

	/// <summary>The branch jobs work on here. When empty, whichever one the checkout is on.</summary>
	[StringLength(ValidationLimits.ProjectBranchMaxLength)]
	public string? Branch { get; set; }

	/// <summary>Like <see cref="Project.BuildCommand"/>, run in this repository.</summary>
	[StringLength(500)]
	public string? BuildCommand { get; set; }

	/// <summary>Like <see cref="Project.TestCommand"/>, run in this repository.</summary>
	[StringLength(500)]
	public string? TestCommand { get; set; }

	public int SortOrder { get; set; }

	public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

	/// <summary>The last folder of a path, whichever way its slashes go: the browser can't ask the host.</summary>
	public static string GetFolderName(string? path) =>
		(path ?? string.Empty).Trim().TrimEnd('/', '\\').Split('/', '\\').LastOrDefault() ?? string.Empty;
}
