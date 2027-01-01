using Microsoft.AspNetCore.Components;
using VibeSwarm.Shared.VersionControl;
using VibeSwarm.Shared.VersionControl.Models;

namespace VibeSwarm.Client.Pages;

public partial class JobDetail : ComponentBase
{
    // Git branch state
    private string? _branchName = null;
    private bool _isGitRepository = false;
    private bool _showCreateBranchModal = false;
    private bool _isCreatingBranch = false;
    private string? _createBranchError = null;
    private bool _isSyncingWithOrigin = false;
    private bool _isRefreshingBranches = false;
    private bool _isPruningBranches = false;
    private bool _showMergeBranchDialog = false;

    // Commit and push state
    private string _commitMessage = string.Empty;
    private bool _isPushing = false;
    private bool _isCheckingGitDiff = false;
    private bool _isLoadingGitDiff = false;
    private bool _isLoadingSummary = false;
    private string? _summaryError = null;
    private string _pushStatus = "Pushing...";
    private string? _pushError = null;
    private bool _changesPushed = false;
    private string? _pushedCommitHash = null;
    private bool _isCreatingPullRequest = false;
    private bool _isMergingBranch = false;
    private CancellationTokenSource? _pushCancellationTokenSource;
    private const int PushTimeoutSeconds = 120;
    private bool _commitMessageInitialized = false;

    // Working copy comparison state
    private bool _isComparingWorkingCopy = false;
    private bool _workingCopyComparisonDone = false;
    private bool _workingCopyMatches = true;
    private List<string> _workingCopyMissingFiles = new();
    private List<string> _workingCopyExtraFiles = new();
    private List<string> _workingCopyModifiedFiles = new();

    #region Git Operations

    private async Task LoadBranchName()
    {
        try
        {
            if (Job is { StartsOutsideRepositories: true })
            {
                // Settled as the job started, so there is nothing to ask git.
                _isGitRepository = true;
                var branches = Job.Repositories!.Select(repository => repository.Branch).Distinct().ToList();
                _branchName = branches.Count == 1 ? branches[0] : null;
            }
            else if (Job?.Project?.WorkingPath != null)
            {
                _isGitRepository = await VersionControlService.IsGitRepositoryAsync(Job.Project.WorkingPath);
                if (_isGitRepository)
                {
                    _branchName = await VersionControlService.GetCurrentBranchAsync(Job.Project.WorkingPath);
                }
            }
        }
        catch
        {
            _isGitRepository = false;
        }
    }

    private void ShowCreateBranchModal()
    {
        if (!ShowGitActions || _isSyncingWithOrigin || _isRefreshingBranches || _isPruningBranches)
        {
            return;
        }

        _showCreateBranchModal = true;
        _createBranchError = null;
    }

    private void ShowMergeBranchDialog()
    {
        if (!ShowGitActions || _isSyncingWithOrigin || _isRefreshingBranches || _isPruningBranches)
        {
            return;
        }

        _showMergeBranchDialog = true;
    }

    // Merging into the job's own target is what the delivery card's merge does, so record it the same way.
    // Uncommitted job work stays out of a merge, so the job only counts as merged once it was committed.
    private async Task HandleBranchMerged(string targetBranch)
    {
        if (Job == null || Job.MergedAt != null || string.IsNullOrWhiteSpace(Job.GitCommitHash) ||
            !string.Equals(targetBranch, EffectiveTargetBranch, StringComparison.Ordinal))
        {
            return;
        }

        Job.MergedAt = DateTime.UtcNow;
        try
        {
            await JobService.UpdateGitDeliveryAsync(Job.Id, mergedAt: Job.MergedAt);
        }
        catch (Exception ex)
        {
            NotificationService.ShowProjectError(Job.Project?.Name, $"Merged, but couldn't record it on the job: {ex.Message}");
        }
    }

    private async Task CreateBranch(string branchName)
    {
        if (string.IsNullOrWhiteSpace(branchName) || Job?.Project?.WorkingPath == null)
        {
            return;
        }

        _isCreatingBranch = true;
        _createBranchError = null;
        StateHasChanged();

        try
        {
            var trimmedBranchName = branchName.Trim();
            var result = await VersionControlService.CreateBranchAsync(Job.Project.WorkingPath, trimmedBranchName, switchToBranch: true);

            if (result.Success)
            {
                _branchName = result.BranchName ?? trimmedBranchName;
                _showCreateBranchModal = false;
                NotificationService.ShowProjectSuccess(Job?.Project?.Name, $"Created and switched to branch '{_branchName}'.");
            }
            else
            {
                _createBranchError = result.Error ?? "Failed to create branch.";
            }
        }
        catch (Exception ex)
        {
            _createBranchError = $"Error creating branch: {ex.Message}";
        }
        finally
        {
            _isCreatingBranch = false;
            StateHasChanged();
        }
    }

    private async Task SyncWithOrigin()
    {
        if (_isSyncingWithOrigin || Job?.Project?.WorkingPath == null)
        {
            return;
        }

        _isSyncingWithOrigin = true;
        StateHasChanged();

        try
        {
            var result = await VersionControlService.SyncWithOriginAsync(Job.Project.WorkingPath);
            if (result.Success)
            {
                await LoadBranchName();
                NotificationService.ShowProjectSuccess(Job?.Project?.Name, string.IsNullOrWhiteSpace(_branchName)
                    ? "Successfully synced with origin."
                    : $"Successfully synced with origin/{_branchName}.");
            }
            else
            {
                NotificationService.ShowProjectError(Job?.Project?.Name, result.Error ?? "Failed to sync with origin.");
            }
        }
        catch (Exception ex)
        {
            NotificationService.ShowProjectError(Job?.Project?.Name, $"Error syncing with origin: {ex.Message}");
        }
        finally
        {
            _isSyncingWithOrigin = false;
            StateHasChanged();
        }
    }

    private async Task RefreshBranches()
    {
        if (_isRefreshingBranches || Job?.Project?.WorkingPath == null)
        {
            return;
        }

        _isRefreshingBranches = true;
        StateHasChanged();

        try
        {
            await VersionControlService.FetchAsync(Job.Project.WorkingPath);
            await LoadBranchName();
            NotificationService.ShowProjectSuccess(Job?.Project?.Name, "Branch information refreshed.");
        }
        catch (Exception ex)
        {
            NotificationService.ShowProjectError(Job?.Project?.Name, $"Failed to refresh branches: {ex.Message}");
        }
        finally
        {
            _isRefreshingBranches = false;
            StateHasChanged();
        }
    }

    private async Task PruneRemoteBranches()
    {
        if (_isPruningBranches || Job?.Project?.WorkingPath == null)
        {
            return;
        }

        _isPruningBranches = true;
        StateHasChanged();

        try
        {
            var result = await VersionControlService.PruneRemoteBranchesAsync(Job.Project.WorkingPath);
            if (result.Success)
            {
                await LoadBranchName();
                NotificationService.ShowProjectSuccess(Job?.Project?.Name, "Stale remote branches pruned successfully.");
            }
            else
            {
                NotificationService.ShowProjectError(Job?.Project?.Name, result.Error ?? "Failed to prune stale branches.");
            }
        }
        catch (Exception ex)
        {
            NotificationService.ShowProjectError(Job?.Project?.Name, $"Error pruning stale branches: {ex.Message}");
        }
        finally
        {
            _isPruningBranches = false;
            StateHasChanged();
        }
    }

    private async Task RefreshSummary()
    {
        if (Job == null) return;

        _isLoadingSummary = true;
        _summaryError = null;
        StateHasChanged();

        try
        {
            await RefreshJobSafely();

            if (Job != null && string.IsNullOrWhiteSpace(Job.SessionSummary) && !string.IsNullOrEmpty(Job.GitDiff))
            {
                var localSummary = VibeSwarm.Shared.Services.JobSummaryGenerator.GenerateSummary(Job);
                if (!string.IsNullOrWhiteSpace(localSummary))
                {
                    _commitMessage = localSummary;
                    _commitMessageInitialized = true;
                }
                else
                {
                    _summaryError = "Unable to generate a summary. Please write your own commit message.";
                }
            }
        }
        catch (Exception)
        {
            _summaryError = "Failed to refresh summary. Please try again or write your own commit message.";
        }
        finally
        {
            _isLoadingSummary = false;
            StateHasChanged();
        }
    }

    private async Task CheckGitDiffAsync()
    {
        if (Job?.Project?.WorkingPath == null || _isCheckingGitDiff) return;

        _isCheckingGitDiff = true;
        StateHasChanged();

        try
        {
            var gitDiff = await ReadDiffAsync(checkout => VersionControlService.GetWorkingDirectoryDiffAsync(checkout.Path, checkout.CommitBefore));
            await JobService.UpdateGitDiffAsync(Job.Id, gitDiff);
            await RefreshJobSafely();

            if (!string.IsNullOrEmpty(gitDiff) && string.IsNullOrWhiteSpace(_commitMessage))
            {
                var localSummary = VibeSwarm.Shared.Services.JobSummaryGenerator.GenerateSummary(gitDiff, Job.GoalPrompt,
                    Job.ConsoleOutput);
                if (!string.IsNullOrWhiteSpace(localSummary))
                {
                    _commitMessage = localSummary;
                    _commitMessageInitialized = true;
                }
            }
        }
        catch (Exception ex)
        {
            NotificationService.ShowProjectError(Job?.Project?.Name, $"Error checking git changes: {ex.Message}");
        }
        finally
        {
            _isCheckingGitDiff = false;
            StateHasChanged();
        }
    }

    private async Task CompareWithWorkingCopy()
    {
        if (Job?.Project?.WorkingPath == null || string.IsNullOrEmpty(Job.GitDiff) || _isComparingWorkingCopy) return;

        _isComparingWorkingCopy = true;
        _workingCopyMissingFiles.Clear();
        _workingCopyExtraFiles.Clear();
        _workingCopyModifiedFiles.Clear();
        StateHasChanged();

        try
        {
            var currentDiff = await ReadDiffAsync(async checkout =>
            {
                var diff = await VersionControlService.GetWorkingDirectoryDiffAsync(checkout.Path, checkout.CommitBefore);
                return string.IsNullOrEmpty(diff) && !string.IsNullOrEmpty(checkout.CommitBefore)
                    ? await VersionControlService.GetCommitRangeDiffAsync(checkout.Path, checkout.CommitBefore)
                    : diff;
            });

            var jobFiles = GitDiffParser.ParseDiff(Job.GitDiff);
            var currentFiles = GitDiffParser.ParseDiff(currentDiff ?? string.Empty);

            var (missing, extra, modified) = GitDiffParser.CompareDiffs(jobFiles, currentFiles);
            _workingCopyMissingFiles = missing;
            _workingCopyExtraFiles = extra;
            _workingCopyModifiedFiles = modified;

            _workingCopyMatches = !missing.Any() && !extra.Any() && !modified.Any();
            _workingCopyComparisonDone = true;
        }
        catch (Exception)
        {
            _workingCopyComparisonDone = true;
            _workingCopyMatches = false;
        }
        finally
        {
            _isComparingWorkingCopy = false;
            await InvokeAsync(StateHasChanged);
        }
    }

    private async Task CommitAndPushChanges()
    {
        if (Job?.Project?.WorkingPath == null || string.IsNullOrWhiteSpace(_commitMessage)) return;

        _isPushing = true;
        _pushError = null;
        _pushStatus = "Checking for changes...";
        StateHasChanged();

        _pushCancellationTokenSource?.Cancel();
        _pushCancellationTokenSource = new CancellationTokenSource(TimeSpan.FromSeconds(PushTimeoutSeconds * Checkouts.Count));

        try
        {
            string? firstCommit = null;
            foreach (var checkout in Checkouts)
            {
                var result = await CommitAndPushAsync(checkout, _pushCancellationTokenSource.Token);
                if (result == null)
                {
                    continue;
                }

                if (!result.Success)
                {
                    _pushError = checkout.Describe(result.Error ?? "An unknown error occurred");
                    NotificationService.ShowProjectError(Job?.Project?.Name, _pushError);
                    return;
                }

                firstCommit ??= result.CommitHash;
                if (checkout.Name == null)
                {
                    _branchName = result.BranchName ?? _branchName;
                }

                await RecordCommitAsync(checkout, result.CommitHash);
            }

            _changesPushed = true;
            _pushedCommitHash = firstCommit;
            NotificationService.ShowProjectSuccess(Job?.Project?.Name, "Changes committed and pushed successfully!");
            if (!string.IsNullOrEmpty(firstCommit) && Job != null)
            {
                Job.GitCommitHash = firstCommit;
            }
        }
        catch (OperationCanceledException)
        {
            _pushError = "Push operation timed out. Please check your network connection and try again.";
            NotificationService.ShowProjectError(Job?.Project?.Name, _pushError);
        }
        catch (Exception ex)
        {
            _pushError = $"Unexpected error: {ex.Message}";
            NotificationService.ShowProjectError(Job?.Project?.Name, _pushError);
        }
        finally
        {
            _isPushing = false;
            _pushStatus = "Pushing...";
            StateHasChanged();
        }
    }

    private async Task CreatePullRequest()
    {
        if (Job?.Project?.WorkingPath == null || !CanCreatePullRequest || string.IsNullOrWhiteSpace(EffectiveTargetBranch) || string.IsNullOrWhiteSpace(_branchName))
        {
            return;
        }

        _isCreatingPullRequest = true;
        _pushError = null;
        StateHasChanged();

        try
        {
            if (!_changesPushed)
            {
                await CommitAndPushChanges();
                if (!_changesPushed || Job == null)
                {
                    return;
                }
            }

            var prTitle = VibeSwarm.Shared.Services.JobSummaryGenerator.BuildCommitSubject(Job);
            var prBody = BuildPullRequestBody();
            var result = await VersionControlService.CreatePullRequestAsync(
                Job.Project.WorkingPath,
                _branchName,
                EffectiveTargetBranch,
                prTitle,
                prBody);

            if (!result.Success)
            {
                _pushError = result.Error ?? "Failed to create pull request.";
                NotificationService.ShowProjectError(Job?.Project?.Name, _pushError);
                return;
            }

            Job.PullRequestNumber = result.PullRequestNumber;
            Job.PullRequestUrl = result.PullRequestUrl;
            Job.PullRequestCreatedAt = DateTime.UtcNow;
            _changesPushed = true;

            await JobService.UpdateGitDeliveryAsync(
                Job.Id,
                commitHash: Job.GitCommitHash,
                pullRequestNumber: result.PullRequestNumber,
                pullRequestUrl: result.PullRequestUrl,
                pullRequestCreatedAt: Job.PullRequestCreatedAt);

            NotificationService.ShowProjectSuccess(Job?.Project?.Name, result.PullRequestUrl is null
                ? "Pull request created successfully."
                : $"Pull request created: {result.PullRequestUrl}");
        }
        catch (Exception ex)
        {
            _pushError = $"Error creating pull request: {ex.Message}";
            NotificationService.ShowProjectError(Job?.Project?.Name, _pushError);
        }
        finally
        {
            _isCreatingPullRequest = false;
            StateHasChanged();
        }
    }

    private async Task MergeBranchIntoTarget()
    {
        if (Job?.Project?.WorkingPath == null || !CanMergeBranch || string.IsNullOrWhiteSpace(EffectiveTargetBranch) || string.IsNullOrWhiteSpace(_branchName))
        {
            return;
        }

        _isMergingBranch = true;
        _pushError = null;
        StateHasChanged();

        try
        {
            var result = await VersionControlService.MergeBranchAsync(
                Job.Project.WorkingPath,
                _branchName,
                EffectiveTargetBranch,
                "origin",
                progress =>
                {
                    _pushStatus = progress;
                    InvokeAsync(StateHasChanged);
                });

            if (!result.Success)
            {
                _pushError = result.Error ?? "Failed to merge branch.";
                NotificationService.ShowProjectError(Job?.Project?.Name, _pushError);
                return;
            }

            Job.MergedAt = DateTime.UtcNow;
            Job.GitCommitHash = result.CommitHash ?? Job.GitCommitHash;
            _pushedCommitHash = Job.GitCommitHash;
            _changesPushed = true;
            _branchName = result.BranchName ?? EffectiveTargetBranch;

            await JobService.UpdateGitDeliveryAsync(
                Job.Id,
                commitHash: result.CommitHash,
                mergedAt: Job.MergedAt);

            var mergedBranchName = Job?.Branch ?? _branchName;
            NotificationService.ShowProjectSuccess(Job?.Project?.Name, $"Merged '{mergedBranchName}' into '{EffectiveTargetBranch}'.");
            await LoadBranchName();
        }
        catch (Exception ex)
        {
            _pushError = $"Error merging branch: {ex.Message}";
            NotificationService.ShowProjectError(Job?.Project?.Name, _pushError);
        }
        finally
        {
            _isMergingBranch = false;
            _pushStatus = "Pushing...";
            StateHasChanged();
        }
    }

    private string BuildPullRequestBody()
    {
        if (Job == null || string.IsNullOrWhiteSpace(_branchName) || string.IsNullOrWhiteSpace(EffectiveTargetBranch))
        {
            return string.Empty;
        }

        var lines = new List<string>
        {
            "## VibeSwarm Job",
            string.Empty,
            $"- Source branch: `{_branchName}`",
            $"- Target branch: `{EffectiveTargetBranch}`",
            string.Empty,
            "### Goal",
            Job.GoalPrompt.Trim()
        };

        if (!string.IsNullOrWhiteSpace(Job.Title))
        {
            lines.Insert(4, $"- Job: `{Job.Title}`");
        }

        if (!string.IsNullOrWhiteSpace(Job.SessionSummary))
        {
            lines.Add(string.Empty);
            lines.Add("### Session Summary");
            lines.Add(Job.SessionSummary.Trim());
        }

        return string.Join("\n", lines);
    }

    #endregion
}
