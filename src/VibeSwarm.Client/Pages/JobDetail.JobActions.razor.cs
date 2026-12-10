using Microsoft.AspNetCore.Components;
using VibeSwarm.Client.Components.Jobs;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Inference;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.VersionControl;

namespace VibeSwarm.Client.Pages;

public partial class JobDetail : ComponentBase
{
    // Job action loading state
    private bool IsCancelling { get; set; }
    private bool IsForceCancelling { get; set; }
    private bool IsRetrying { get; set; }
    private bool IsResuming { get; set; }
    private bool IsForceResetting { get; set; }
    private bool IsRunningNext { get; set; }

    // Why a queued job has not started yet; null once it leaves the queue.
    private JobQueueStatus? _queueStatus;

    // Retry modal state
    private bool _showRetryModal = false;
    private Idea? _linkedIdea;

	#region Job Actions

	private void ResetJobDetailState()
	{
		Job = null;
		_steps = [];
		_linkedIdea = null;
		_liveCommand = null;
		_showGitDiff = true;
		_parsedDiffFiles.Clear();
		_interactionChoices = null;
		_interactionError = null;
		_isSubmittingResponse = false;
		_showRetryModal = false;
		IsCancelling = false;
		IsForceCancelling = false;
		IsRetrying = false;
		IsForceResetting = false;

		_liveOutput.Reset();

		_pendingSessionMessages.Clear();
		_pendingOutputUpdate = false;

		_branchName = null;
		_isGitRepository = false;
		_showCreateBranchModal = false;
		_isCreatingBranch = false;
		_createBranchError = null;
		_isSyncingWithOrigin = false;
		_isRefreshingBranches = false;
		_isPruningBranches = false;
		_commitMessage = string.Empty;
		_isPushing = false;
		_isCheckingGitDiff = false;
		_isLoadingGitDiff = false;
		_isLoadingSummary = false;
		_summaryError = null;
		_pushStatus = "Pushing...";
		_pushError = null;
		_changesPushed = false;
		_pushedCommitHash = null;
		_isCreatingPullRequest = false;
		_isMergingBranch = false;
		_commitMessageInitialized = false;
		_isComparingWorkingCopy = false;
		_workingCopyComparisonDone = false;
		_workingCopyMatches = true;
		_workingCopyMissingFiles.Clear();
		_workingCopyExtraFiles.Clear();
		_workingCopyModifiedFiles.Clear();

		_pushCancellationTokenSource?.Cancel();
		_pushCancellationTokenSource?.Dispose();
		_pushCancellationTokenSource = null;

		_isCheckingUncommittedChanges = false;
		_hasCheckedUncommittedChanges = false;
		_hasUncommittedChanges = false;
		_uncommittedDiffFiles.Clear();
		_uncommittedChangesError = null;
		_isDiscardingChanges = false;
		_uncommittedCommitMessage = string.Empty;
		_isCommittingUncommittedChanges = false;
	}

	private async Task LoadJob()
	{
        try
        {
            var previousStatus = Job?.Status;
            Job = await JobService.GetByIdWithMessagesAsync(JobId);
            if (previousStatus.HasValue && Job != null)
            {
                ClearLiveOutputForNewRun(previousStatus.Value, Job.Status);
            }

            _linkedIdea = Job == null ? null : await IdeaService.GetByJobIdAsync(Job.Id);

            if (Job != null && !string.IsNullOrWhiteSpace(Job.SessionSummary))
            {
                if (string.IsNullOrWhiteSpace(_commitMessage) || !_commitMessageInitialized)
                {
                    _commitMessage = VibeSwarm.Shared.Services.JobSummaryGenerator.BuildCommitSubject(Job);
                    _commitMessageInitialized = true;
                    _isLoadingSummary = false;
                }
            }

            if (Job != null && !string.IsNullOrEmpty(Job.GitCommitHash))
            {
                _pushedCommitHash = Job.GitCommitHash;
                _changesPushed = !string.IsNullOrWhiteSpace(Job.PullRequestUrl)
                    || Job.MergedAt.HasValue
                    || Job.Project?.AutoCommitMode == AutoCommitMode.CommitAndPush
                    || Job.GitChangeDeliveryMode == GitChangeDeliveryMode.PullRequest;
            }

            // A running job's output comes from the server's live copy, so every device shows the
            // same lines however late it opened the page, and a refresh fills in any it missed.
            if (Job != null && IsJobActive)
            {
                await CatchUpLiveOutputAsync();
            }

            // Otherwise persisted console output rebuilds the chat-style transcript, as after the
            // job has completed. (While running, it holds only the newest part of the output.)
            if (Job != null && !string.IsNullOrEmpty(Job.ConsoleOutput) && !_liveOutput.IsSynced && _liveOutput.IsEmpty)
            {
                _liveOutput.LoadSavedOutput(Job.ConsoleOutput);
            }

            if (Job != null && Job.Status == JobStatus.Paused && !string.IsNullOrEmpty(Job.InteractionChoices))
            {
                try { _interactionChoices = System.Text.Json.JsonSerializer.Deserialize<List<string>>(Job.InteractionChoices); }
                catch { _interactionChoices = null; }
            }
            else if (Job?.Status != JobStatus.Paused)
            {
                _interactionChoices = null;
            }

            if (Job != null && !string.IsNullOrEmpty(Job.GitDiff))
            {
                _parsedDiffFiles = GitDiffParser.ParseDiff(Job.GitDiff);

                if (string.IsNullOrEmpty(Job.GitCommitHash) && !_changesPushed && !_workingCopyComparisonDone &&
                    !IsJobActive && Job.Project?.WorkingPath != null)
                {
                    _ = CompareWithWorkingCopy();
                }
            }

            if (Job != null && ShowJobOutcomeSummary && _changeSets.Count == 0)
            {
                try { _changeSets = (await JobService.GetChangeSetsAsync(Job.Id)).ToList(); }
                catch { /* non-critical — page still works without change history */ }
            }

            await LoadQueueStatusAsync();

            ReconcilePendingSessionMessages();

            if (Job != null && (Job.Status == JobStatus.Failed || Job.Status == JobStatus.Cancelled) &&
                Job.Project?.WorkingPath != null && !_hasCheckedUncommittedChanges)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(500);
                        if (!_disposed) await InvokeAsync(async () => await CheckUncommittedChangesAsync());
                    }
                    catch { }
                });
            }
        }
        catch (Exception) when (!IsLoading)
        {
            // During refresh cycles, swallow the error so the existing page state is preserved.
            // The next poll or SignalR push will retry. Only throw during initial load so the
            // page can show a proper error state.
            return;
        }
        finally
        {
            IsLoading = false;
        }
    }

    private async Task LoadQueueStatusAsync()
    {
        if (Job?.Status != JobStatus.New)
        {
            _queueStatus = null;
            return;
        }

        try { _queueStatus = await JobService.GetQueueStatusAsync(Job.Id); }
        catch { /* non-critical — the queued notice still shows without a reason */ }
    }

    private async Task RunNext()
    {
        if (Job == null || IsRunningNext) return;

        IsRunningNext = true;

        try
        {
            if (await JobService.RunNextAsync(Job.Id))
            {
                var provider = Job.Provider?.Name;
                NotificationService.ShowProjectSuccess(Job.Project?.Name, string.IsNullOrWhiteSpace(provider)
                    ? "This job runs next."
                    : $"This job runs next, as soon as {provider} is free.");
            }
            else
            {
                NotificationService.ShowProjectError(Job.Project?.Name, "This job is no longer queued.");
            }

            await LoadJob();
        }
        catch (Exception ex)
        {
            NotificationService.ShowProjectError(Job.Project?.Name, $"Could not move the job up: {ex.Message}");
        }
        finally
        {
            IsRunningNext = false;
        }
    }

    private async Task CancelJob()
    {
        if (Job == null) return;

        IsCancelling = true;

        try
        {
            var result = await JobService.RequestCancellationAsync(Job.Id);
            if (result)
            {
                NotificationService.ShowProjectSuccess(Job.Project?.Name, "Cancellation requested. The job will be cancelled shortly.");
                await LoadJob();
            }
            else
            {
                NotificationService.ShowProjectError(Job.Project?.Name, "Could not cancel the job. It may have already completed.");
            }
        }
        catch (Exception ex)
        {
            NotificationService.ShowProjectError(Job.Project?.Name, $"Error cancelling job: {ex.Message}");
        }
        finally
        {
            IsCancelling = false;
        }
    }

    private async Task ForceCancelJob()
    {
        if (Job == null) return;

        IsForceCancelling = true;

        try
        {
            var result = await JobService.ForceCancelAsync(Job.Id);
            if (result)
            {
                NotificationService.ShowProjectSuccess(Job.Project?.Name, "Job has been force-cancelled.");
                await LoadJob();
            }
            else
            {
                NotificationService.ShowProjectError(Job.Project?.Name, "Could not force-cancel the job. It may have already completed.");
            }
        }
        catch (Exception ex)
        {
            NotificationService.ShowProjectError(Job.Project?.Name, $"Error force-cancelling job: {ex.Message}");
        }
        finally
        {
            IsForceCancelling = false;
        }
    }

    private async Task RetryJob()
    {
        if (Job == null) return;

        IsRetrying = true;

        try
        {
            var result = await JobService.ResetJobAsync(Job.Id);
            if (result)
            {
                NotificationService.ShowProjectSuccess(Job.Project?.Name, "Job has been reset and will be retried shortly.");
                await LoadJob();
            }
            else
            {
                NotificationService.ShowProjectError(Job.Project?.Name, "Could not retry the job. It may not be in a terminal state.");
            }
        }
        catch (Exception ex)
        {
            NotificationService.ShowProjectError(Job.Project?.Name, $"Error retrying job: {ex.Message}");
        }
        finally
        {
            IsRetrying = false;
        }
    }

    private async Task ResumeInterruptedJob()
    {
        if (Job == null) return;

        IsResuming = true;

        try
        {
            if (await JobService.ResumeJobAsync(Job.Id))
            {
                NotificationService.ShowProjectSuccess(Job.Project?.Name, "The job will continue where it left off.");
                await LoadJob();
            }
            else
            {
                NotificationService.ShowProjectError(Job.Project?.Name, "Could not resume the job.");
            }
        }
        catch (Exception ex)
        {
            NotificationService.ShowProjectError(Job.Project?.Name, $"Error resuming job: {ex.Message}");
        }
        finally
        {
            IsResuming = false;
        }
    }

    private async Task ForceResetJob()
    {
        if (Job == null) return;

        var confirmed = await JSRuntime.InvokeAsync<bool>("confirm",
            new object[] { "Are you sure you want to mark this job as Failed? This cannot be undone, but you can retry afterward." });
        if (!confirmed) return;

        IsForceResetting = true;

        try
        {
            var result = await JobService.ForceFailJobAsync(Job.Id);
            if (result)
            {
                NotificationService.ShowProjectSuccess(Job.Project?.Name, "Job has been marked as failed.");
                await LoadJob();
            }
            else
            {
                NotificationService.ShowProjectError(Job.Project?.Name, "Could not mark the job as failed. It may already be in a terminal state.");
            }
        }
        catch (Exception ex)
        {
            NotificationService.ShowProjectError(Job.Project?.Name, $"Error marking job as failed: {ex.Message}");
        }
        finally
        {
            IsForceResetting = false;
        }
    }

    // The inference model tried first for follow-ups ("qwen3 on Desktop"), or null when none can
    // write them; the same models answer agents' questions.
    private string? _followUpDraftModel;

    private async Task LoadFollowUpDraftAvailabilityAsync()
    {
        try
        {
            var providers = await InferenceProviderService.GetAllAsync();
            var (provider, model) = InferenceTaskModels.Candidates(providers, InferenceTaskModels.AgentAnswer).FirstOrDefault();
            _followUpDraftModel = provider == null ? null : $"{model.ModelId} on {provider.Name}";
            if (_followUpDraftModel != null && !_disposed)
            {
                await InvokeAsync(StateHasChanged);
            }
        }
        catch
        {
            _followUpDraftModel = null;
        }
    }

    private Task<FollowUpDraft> DraftFollowUpAsync(FollowUpDraftRequest request)
        => JobService.DraftFollowUpAsync(Job!.Id, request);

    private async Task<bool> ContinueJobWithFollowUp(ContinueJobRequest request)
    {
        if (Job == null || string.IsNullOrWhiteSpace(request.FollowUpPrompt)) return false;

        var trimmedFollowUp = request.FollowUpPrompt.Trim();
        var submittedAt = DateTime.UtcNow;

        var optimisticMessage = new JobMessage
        {
            Id = Guid.NewGuid(),
            JobId = Job.Id,
            Role = MessageRole.User,
            Content = trimmedFollowUp,
            CreatedAt = submittedAt,
            Source = MessageSource.User,
            Level = MessageLevel.Normal
        };
        _pendingSessionMessages.Add(optimisticMessage);

        try
        {
            var result = await JobService.ContinueJobAsync(Job.Id, trimmedFollowUp, request.Attachments);
            if (!result)
            {
                _pendingSessionMessages.Remove(optimisticMessage);
                NotificationService.ShowProjectError(Job.Project?.Name, "Could not continue the job. It may be in an active state.");
                StateHasChanged();
                return false;
            }

            ClearLiveOutputForNewRun(Job.Status, JobStatus.New);
            Job.Status = JobStatus.New;
            Job.CompletedAt = null;
            Job.CurrentActivity = "Queued follow-up instructions...";
            Job.LastActivityAt = submittedAt;

            NotificationService.ShowSuccess("Follow-up instructions queued. The job will continue shortly.", "Job Continued");
            await LoadJob();
            StateHasChanged();
            return true;
        }
        catch (Exception ex)
        {
            _pendingSessionMessages.Remove(optimisticMessage);
            NotificationService.ShowProjectError(Job.Project?.Name, $"Failed to continue job: {ex.Message}");
            StateHasChanged();
            return false;
        }
    }

    /// <summary>
    /// A finished job going back to the queue is starting a new run (a follow-up or a retry).
    /// The buffered output is the previous run's, and replaying it would show that run twice.
    /// </summary>
    private void ClearLiveOutputForNewRun(JobStatus previousStatus, JobStatus newStatus)
    {
        if (IsFinishedStatus(previousStatus) && !IsFinishedStatus(newStatus))
        {
            _liveOutput.Reset();
        }
    }

    private static bool IsFinishedStatus(JobStatus status)
        => status is JobStatus.Completed or JobStatus.Failed or JobStatus.Cancelled or JobStatus.Stalled;

    private void ShowRetryModal() => _showRetryModal = true;

    private async Task HandleRetryWithOptions(RetryJobModal.RetryOptions options)
    {
        if (Job == null) return;

        IsRetrying = true;
        _showRetryModal = false;

        try
        {
            var result = await JobService.ResetJobWithOptionsAsync(Job.Id, profileId: options.ProfileId);
            if (result)
            {
                NotificationService.ShowProjectSuccess(Job.Project?.Name, "Job has been reset with new options and will be retried shortly.");
                await LoadJob();
            }
            else
            {
                NotificationService.ShowProjectError(Job.Project?.Name, "Could not retry the job. It may not be in a terminal state or the provider is invalid.");
            }
        }
        catch (Exception ex)
        {
            NotificationService.ShowProjectError(Job.Project?.Name, $"Error retrying job: {ex.Message}");
        }
        finally
        {
            IsRetrying = false;
        }
    }

    #endregion
}
