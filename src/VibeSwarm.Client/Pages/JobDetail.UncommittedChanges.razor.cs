using Microsoft.AspNetCore.Components;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Utilities;
using VibeSwarm.Shared.VersionControl;
using VibeSwarm.Shared.VersionControl.Models;

namespace VibeSwarm.Client.Pages;

public partial class JobDetail : ComponentBase
{
    // Uncommitted changes state
    private bool _isCheckingUncommittedChanges = false;
    private bool _hasCheckedUncommittedChanges = false;
    private bool _hasUncommittedChanges = false;
    private List<DiffFile> _uncommittedDiffFiles = new();
    private string? _uncommittedChangesError = null;
    private bool _isDiscardingChanges = false;
    private string _uncommittedCommitMessage = string.Empty;
    private bool _isCommittingUncommittedChanges = false;

    #region Uncommitted Changes

    private async Task CheckUncommittedChangesAsync()
    {
        if (Job?.Project?.WorkingPath == null || _isCheckingUncommittedChanges) return;

        _isCheckingUncommittedChanges = true;
        _uncommittedChangesError = null;
        _uncommittedDiffFiles.Clear();
        StateHasChanged();

        try
        {
            _hasUncommittedChanges = (await FindUncommittedAsync()).Count > 0;

            if (_hasUncommittedChanges)
            {
                var diff = await ReadDiffAsync(checkout => VersionControlService.GetWorkingDirectoryDiffAsync(checkout.Path, null));
                if (!string.IsNullOrEmpty(diff))
                {
                    _uncommittedDiffFiles = GitDiffParser.ParseDiff(diff);

                    if (string.IsNullOrWhiteSpace(_uncommittedCommitMessage))
                    {
                        var prefix = Job.Status == JobStatus.Failed ? "WIP (partial):" : "WIP (cancelled):";
                        var goal = StructuredPrompt.GetHeadline(Job.GoalPrompt);
                        var goalSummary = goal.Length > 60 ? goal[..60] + "..." : goal;
                        _uncommittedCommitMessage = $"{prefix} {goalSummary}";
                    }
                }
            }

            _hasCheckedUncommittedChanges = true;
        }
        catch (Exception ex)
        {
            _uncommittedChangesError = $"Failed to check for uncommitted changes: {ex.Message}";
        }
        finally
        {
            _isCheckingUncommittedChanges = false;
            StateHasChanged();
        }
    }

    private async Task CommitUncommittedChangesAsync()
    {
        if (Job?.Project?.WorkingPath == null || string.IsNullOrWhiteSpace(_uncommittedCommitMessage) ||
            _isCommittingUncommittedChanges) return;

        _isCommittingUncommittedChanges = true;
        _uncommittedChangesError = null;
        StateHasChanged();

        try
        {
            var commits = new List<string>();
            foreach (var checkout in WorksInSeveralRepositories ? await FindUncommittedAsync() : Checkouts)
            {
                var commitResult = await VersionControlService.CommitAllChangesAsync(checkout.Path, _uncommittedCommitMessage);
                if (!commitResult.Success)
                {
                    _uncommittedChangesError = $"Failed to commit: {checkout.Describe(commitResult.Error ?? "unknown error")}";
                    return;
                }

                commits.Add(checkout.Describe(commitResult.CommitHash?[..7] ?? "unknown"));
            }

            NotificationService.ShowSuccess($"Changes committed successfully: {string.Join(", ", commits)}", "Committed");
            _hasUncommittedChanges = false;
            _uncommittedDiffFiles.Clear();
            _uncommittedCommitMessage = string.Empty;
            _hasCheckedUncommittedChanges = false;
        }
        catch (Exception ex)
        {
            _uncommittedChangesError = $"Failed to commit changes: {ex.Message}";
        }
        finally
        {
            _isCommittingUncommittedChanges = false;
            StateHasChanged();
        }
    }

    private async Task DiscardUncommittedChangesAsync()
    {
        if (Job?.Project?.WorkingPath == null || _isDiscardingChanges) return;

        _isDiscardingChanges = true;
        _uncommittedChangesError = null;
        StateHasChanged();

        try
        {
            foreach (var checkout in Checkouts)
            {
                var result = await VersionControlService.DiscardAllChangesAsync(checkout.Path);
                if (!result.Success)
                {
                    _uncommittedChangesError = $"Failed to discard changes: {checkout.Describe(result.Error ?? "unknown error")}";
                    return;
                }
            }

            NotificationService.ShowSuccess("All uncommitted changes have been discarded.", "Changes discarded");
            _hasUncommittedChanges = false;
            _uncommittedDiffFiles.Clear();
            _uncommittedCommitMessage = string.Empty;
            _hasCheckedUncommittedChanges = false;
        }
        catch (Exception ex)
        {
            _uncommittedChangesError = $"Failed to discard changes: {ex.Message}";
        }
        finally
        {
            _isDiscardingChanges = false;
            StateHasChanged();
        }
    }

    #endregion
}
