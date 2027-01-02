using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.VersionControl.Models;

namespace VibeSwarm.Client.Pages;

/// <summary>Which of the project's repositories the branch, changes and git actions are about.</summary>
public partial class ProjectDetail
{
	private Guid? _selectedRepositoryId;

	private IReadOnlyList<ProjectRepository> Repositories => Project?.GetRepositories() ?? [];

	/// <summary>The one picked in the header, or the first while none is or it was removed.</summary>
	private ProjectRepository? SelectedRepository =>
		Repositories.FirstOrDefault(repository => repository.Id == _selectedRepositoryId) ?? Repositories.FirstOrDefault();

	private string RepositoryPath => SelectedRepository?.Path ?? string.Empty;

	private bool IsFirstRepositorySelected => SelectedRepository == null || SelectedRepository.Id == Project?.Id;

	/// <summary>The branch a new job starts on, which is always one of the first repository's.</summary>
	private string? NewJobBranch => !string.IsNullOrWhiteSpace(Project?.DevelopmentBranch)
		? Project.DevelopmentBranch
		: IsFirstRepositorySelected ? CurrentBranch : null;

	private async Task SelectRepositoryAsync(Guid repositoryId)
	{
		if (repositoryId == SelectedRepository?.Id || IsGitOperationInProgress || _isLoadingGitInfo)
		{
			return;
		}

		_selectedRepositoryId = repositoryId;
		Branches = [];
		CurrentBranch = null;
		CurrentCommitHash = null;
		_changesJobs = null;
		_workingTreeStatus = new GitWorkingTreeStatus();
		_hasUncommittedChangesHeader = false;
		_uncommittedFilesCount = 0;
		await LoadGitInfo();
		RefreshRemoteSyncStatus();
		if (_activeTab == "changes")
		{
			if (!IsGitRepository)
			{
				SetActiveTab("jobs");
				return;
			}

			await EnsureChangesJobsLoadedAsync(force: true);
			await LoadChangesTabData();
		}
	}
}
