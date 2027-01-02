using System.Text.Json;
using System.Text.Json.Serialization;

namespace VibeSwarm.Shared.Data;

/// <summary>
/// One of the repositories a job works in and what became of its work there. Only jobs of a project
/// with several repositories have these; the job's own git fields then sum them up.
/// </summary>
public class JobRepository
{
	/// <summary>The <see cref="ProjectRepository"/>, or the project's own id for its first repository.</summary>
	public Guid RepositoryId { get; set; }

	/// <summary>Leads the job's file paths in this repository, in its diff and in the prompt.</summary>
	public string Name { get; set; } = string.Empty;

	public string Path { get; set; } = string.Empty;

	/// <summary>The branch the work is on.</summary>
	public string? Branch { get; set; }

	/// <summary>See <see cref="Job.GitCommitBefore"/>.</summary>
	public string? GitCommitBefore { get; set; }

	/// <summary>See <see cref="Job.GitCommitHash"/>.</summary>
	public string? GitCommitHash { get; set; }

	/// <summary>See <see cref="Job.WorkSnapshotCommit"/>.</summary>
	public string? WorkSnapshotCommit { get; set; }

	/// <summary>See <see cref="Job.GitCheckpointBranch"/>.</summary>
	public string? RecoveryBranch { get; set; }

	/// <summary>See <see cref="Job.BuildCheckedTreeHash"/>.</summary>
	public string? BuildCheckedTreeHash { get; set; }

	public int? ChangedFilesCount { get; set; }

	public int? PullRequestNumber { get; set; }

	public string? PullRequestUrl { get; set; }

	/// <summary>Why the work here wasn't committed or pushed, when it wasn't.</summary>
	public string? Problem { get; set; }

	public JobRepository Clone() => (JobRepository)MemberwiseClone();

	/// <summary>The same repository for another run of the job, without what came of the last one.</summary>
	public JobRepository StartOver(bool keepSavedWork) => new()
	{
		RepositoryId = RepositoryId,
		Name = Name,
		Path = Path,
		Branch = Branch,
		WorkSnapshotCommit = keepSavedWork ? WorkSnapshotCommit : null
	};
}

/// <summary>How lists of <see cref="JobRepository"/> are stored: as JSON, with null kept null.</summary>
public static class JobRepositoryList
{
	private static readonly JsonSerializerOptions Options = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

	public static string? Format(List<JobRepository>? repositories) =>
		repositories == null ? null : JsonSerializer.Serialize(repositories, Options);

	public static List<JobRepository>? Parse(string? value)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			return null;
		}

		try
		{
			return JsonSerializer.Deserialize<List<JobRepository>>(value, Options);
		}
		catch (JsonException)
		{
			return null;
		}
	}
}
