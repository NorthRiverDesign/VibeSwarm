using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Validation;
using VibeSwarm.Shared.VersionControl;
using VibeSwarm.Web.Services;

namespace VibeSwarm.Shared.Services;

public partial class JobService
{
    public async Task<bool> PauseForInteractionAsync(Guid id, string interactionPrompt, string interactionType,
        string? choices = null, CancellationToken cancellationToken = default)
    {
        var job = await _dbContext.Jobs
            .FirstOrDefaultAsync(j => j.Id == id, cancellationToken);

        if (job == null)
        {
            return false;
        }

        // Only allow pausing jobs that are currently processing
        if (job.Status != JobStatus.Processing && job.Status != JobStatus.Planning && job.Status != JobStatus.Started)
        {
            return false;
        }

        job.Status = JobStatus.Paused;
        job.PendingInteractionPrompt = interactionPrompt;
        job.InteractionType = interactionType;
        job.InteractionChoices = choices;
        job.InteractionRequestedAt = DateTime.UtcNow;
        job.CurrentActivity = "Waiting for user input...";
        job.LastActivityAt = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync(cancellationToken);

        // Notify about status change and interaction request
        if (_jobUpdateService != null)
        {
            try
            {
                await _jobUpdateService.NotifyJobStatusChanged(job.Id, job.Status.ToString());

                // Parse choices if provided
                List<string>? choicesList = null;
                if (!string.IsNullOrEmpty(choices))
                {
                    try
                    {
                        choicesList = System.Text.Json.JsonSerializer.Deserialize<List<string>>(choices);
                    }
                    catch { }
                }

                await _jobUpdateService.NotifyJobInteractionRequired(job.Id, interactionPrompt, interactionType,
                    choicesList, null);
                await _jobUpdateService.NotifyJobListChanged();
            }
            catch { }
        }

        return true;
    }

    public async Task<(string? Prompt, string? Type, string? Choices)?> GetPendingInteractionAsync(Guid id,
        CancellationToken cancellationToken = default)
    {
        var job = await _dbContext.Jobs
            .AsNoTracking()
            .FirstOrDefaultAsync(j => j.Id == id, cancellationToken);

        if (job == null || job.Status != JobStatus.Paused)
        {
            return null;
        }

        return (job.PendingInteractionPrompt, job.InteractionType, job.InteractionChoices);
    }

    public async Task<bool> ResumeJobAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var job = await _dbContext.Jobs
            .Include(j => j.Project)
            .FirstOrDefaultAsync(j => j.Id == id, cancellationToken);

        if (job == null)
        {
            return false;
        }

        if (job.Status == JobStatus.Stalled)
        {
            return await ResumeInterruptedJobAsync(job, cancellationToken);
        }

        // Only allow resuming paused jobs
        if (job.Status != JobStatus.Paused)
        {
            return false;
        }

        job.Status = JobProcessingService.NeedsLeadPlan(job) ? JobStatus.Planning : JobStatus.Processing;
        job.PendingInteractionPrompt = null;
        job.InteractionType = null;
        job.InteractionChoices = null;
        job.InteractionRequestedAt = null;
        job.CurrentActivity = "Resuming...";
        job.LastActivityAt = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync(cancellationToken);

        // Notify about status change and resume
        if (_jobUpdateService != null)
        {
            try
            {
                await _jobUpdateService.NotifyJobStatusChanged(job.Id, job.Status.ToString());
                await _jobUpdateService.NotifyJobResumed(job.Id);
                await _jobUpdateService.NotifyJobListChanged();
            }
            catch { }
        }

        return true;
    }

    /// <summary>
    /// Queues a job that stopped mid-run (a restart, crash, power loss or stall) to carry on where
    /// it left off: the run resumes the agent's session with a recovery prompt, and the work it had
    /// done is restored on top of the freshly synced branch.
    /// </summary>
    private async Task<bool> ResumeInterruptedJobAsync(Job job, CancellationToken cancellationToken)
    {
        var resumeFrom = job.ResumeFromStatus ?? JobStatus.Processing;
        if (!JobStateMachine.TryTransition(job, JobStatus.New, "Resumed from the UI.").Success)
        {
            return false;
        }

        job.ResumeFromStatus = resumeFrom;
        job.ForceFreshSession = false;
        job.CancellationRequested = false;
        job.ErrorMessage = null;
        job.CompletedAt = null;
        job.StartedAt = null;
        job.NotBeforeUtc = null;
        job.WorkerInstanceId = null;
        job.LastHeartbeatAt = null;
        job.ProcessId = null;
        job.CurrentActivity = "Queued to resume where it left off...";
        job.LastActivityAt = DateTime.UtcNow;
        await _dbContext.SaveChangesAsync(cancellationToken);

        if (_jobUpdateService != null)
        {
            try
            {
                await _jobUpdateService.NotifyJobStatusChanged(job.Id, job.Status.ToString());
                await _jobUpdateService.NotifyJobListChanged();
            }
            catch { }
        }

        _jobProcessingService?.TriggerProcessing();
        return true;
    }

    public async Task<bool> ContinueJobAsync(Guid id, string followUpPrompt, IReadOnlyCollection<IdeaAttachmentUpload>? attachments = null, CancellationToken cancellationToken = default)
    {
        var trimmedFollowUp = followUpPrompt?.Trim();
        if (string.IsNullOrWhiteSpace(trimmedFollowUp))
        {
            return false;
        }

        AttachmentFiles.ValidateUploads(attachments, "Follow-ups", "Follow-up");

        var job = await _dbContext.Jobs
            .Include(j => j.Statistics)
            .Include(j => j.PlanningStatistics)
            .Include(j => j.ExecutionStatistics)
            .FirstOrDefaultAsync(j => j.Id == id, cancellationToken);

        if (job == null || job.Status is not (JobStatus.Completed or JobStatus.Stalled or JobStatus.Failed))
        {
            return false;
        }

        var submittedAt = DateTime.UtcNow;
        var message = new JobMessage
        {
            Id = Guid.NewGuid(),
            JobId = job.Id,
            Role = MessageRole.User,
            Content = trimmedFollowUp,
            CreatedAt = submittedAt
        };

        // The files are written first, so the prompt can name them, and removed if the follow-up isn't saved.
        var (attachmentDirectory, attachmentSection) = attachments is { Count: > 0 }
            ? await StoreFollowUpAttachmentsAsync(job, message, attachments, cancellationToken)
            : (null, null);

        try
        {
            await QueueFollowUpAsync(job, message, trimmedFollowUp, attachmentSection, submittedAt, cancellationToken);
        }
        catch
        {
            AttachmentFiles.TryDeleteDirectory(attachmentDirectory);
            throw;
        }

        if (_jobUpdateService != null)
        {
            try
            {
                await _jobUpdateService.NotifyJobStatusChanged(job.Id, job.Status.ToString());
                await _jobUpdateService.NotifyJobListChanged();
            }
            catch { }
        }

        _jobProcessingService?.TriggerProcessing();

        return true;
    }

    private async Task QueueFollowUpAsync(Job job, JobMessage message, string followUp, string? attachmentSection,
        DateTime submittedAt, CancellationToken cancellationToken)
    {
        _dbContext.JobMessages.Add(message);

        // Capture the current change set before clearing it for the follow-up.
        var followUpIndex = await _dbContext.JobChangeSets
            .Where(cs => cs.JobId == job.Id)
            .CountAsync(cancellationToken);

        var changeSet = new JobChangeSet
        {
            Id = Guid.NewGuid(),
            JobId = job.Id,
            FollowUpIndex = followUpIndex,
            CompletedAt = job.CompletedAt,
            GitCommitHash = job.GitCommitHash,
            GitCommitBefore = job.GitCommitBefore,
            ChangedFilesCount = job.ChangedFilesCount,
            GitDiff = job.GitDiff,
            WorkSnapshotCommit = job.WorkSnapshotCommit,
            SessionSummary = job.SessionSummary,
            PullRequestNumber = job.PullRequestNumber,
            PullRequestUrl = job.PullRequestUrl,
            MergedAt = job.MergedAt,
            BuildVerified = job.BuildVerified,
            ModelUsed = job.ModelUsed,
            CreatedAt = submittedAt
        };

        _dbContext.JobChangeSets.Add(changeSet);

        job.GoalPrompt = BuildContinuationPrompt(job.GoalPrompt, followUp, attachmentSection);
        await ResetJobForFollowUp(job, submittedAt, cancellationToken);
        await InitializeExecutionPlanAsync(job, cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Writes a follow-up's files to <c>.vibeswarm/job-attachments/&lt;job&gt;/&lt;message&gt;</c> in the
    /// project's checkout, adds them to the message, and returns the folder and the prompt section
    /// listing them by absolute path.
    /// </summary>
    private async Task<(string? Directory, string? PromptSection)> StoreFollowUpAttachmentsAsync(
        Job job, JobMessage message, IReadOnlyCollection<IdeaAttachmentUpload> uploads, CancellationToken cancellationToken)
    {
        var workingPath = (await _dbContext.Projects
            .Where(p => p.Id == job.ProjectId)
            .Select(p => p.WorkingPath)
            .FirstOrDefaultAsync(cancellationToken))?.Trim();
        if (string.IsNullOrWhiteSpace(workingPath) || !Directory.Exists(workingPath))
        {
            throw new ValidationException("Project working directory was not found, so follow-up attachments cannot be stored.");
        }

        // The files sit in the checkout, so it must ignore .vibeswarm/ before any is written.
        var projectMemoryService = _serviceProvider.GetService<IProjectMemoryService>()
            ?? throw new ValidationException("Follow-up attachments cannot be stored right now.");
        await projectMemoryService.EnsureGitExcludeAsync(workingPath, cancellationToken);

        var directory = AttachmentFiles.GetJobDirectory(workingPath, job.Id, message.Id);
        List<AttachmentFiles.StoredFile> files;
        try
        {
            files = await AttachmentFiles.WriteAsync(workingPath, directory, uploads, cancellationToken);
        }
        catch
        {
            AttachmentFiles.TryDeleteDirectory(directory);
            throw;
        }

        foreach (var file in files)
        {
            message.Attachments.Add(new JobMessageAttachment
            {
                Id = Guid.NewGuid(),
                JobMessageId = message.Id,
                FileName = file.FileName,
                ContentType = file.ContentType,
                RelativePath = file.RelativePath,
                SizeBytes = file.SizeBytes,
                CreatedAt = message.CreatedAt
            });
        }

        return (directory, AttachmentFiles.BuildPromptSection(files.Select(file => (file.FileName, file.ContentType, file.FullPath))));
    }

    public async Task<bool> SendMessageToAgentAsync(Guid id, string message, CancellationToken cancellationToken = default)
    {
        var trimmedMessage = message?.Trim();
        if (string.IsNullOrEmpty(trimmedMessage)
            || trimmedMessage.Length > ValidationLimits.JobAgentMessageMaxLength
            || _jobProcessingService == null)
        {
            return false;
        }

        // Only a working agent takes messages; a job paused on a question gets its answer instead.
        var status = await _dbContext.Jobs
            .Where(j => j.Id == id)
            .Select(j => (JobStatus?)j.Status)
            .FirstOrDefaultAsync(cancellationToken);

        return status == JobStatus.Processing
            && _jobProcessingService.TrySendUserMessage(id, trimmedMessage);
    }

    public async Task<FollowUpDraft> DraftFollowUpAsync(Guid id, FollowUpDraftRequest request, CancellationToken cancellationToken = default)
    {
        var answerer = _serviceProvider.GetService<AgentQuestionAnswerer>();
        return answerer == null
            ? new FollowUpDraft { Error = "Inference isn't available on this server." }
            : await answerer.DraftFollowUpAsync(id, request, cancellationToken);
    }

    public async Task<IEnumerable<Job>> GetPausedJobsAsync(CancellationToken cancellationToken = default)
    {
        return await _dbContext.Jobs
            .Include(j => j.Project)
            .Include(j => j.Provider)
            .Where(j => j.Status == JobStatus.Paused)
            .OrderByDescending(j => j.InteractionRequestedAt ?? j.LastActivityAt)
            .ToListAsync(cancellationToken);
    }

    public async Task<string?> GetLastUsedModelAsync(Guid projectId, Guid providerId, CancellationToken cancellationToken = default)
    {
        return await _dbContext.Jobs
            .Where(j => j.ProjectId == projectId && j.ProviderId == providerId && j.ModelUsed != null)
            .OrderByDescending(j => j.CreatedAt)
            .Select(j => j.ModelUsed)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> ResetJobWithOptionsAsync(Guid id, Guid? providerId = null, string? modelId = null, string? reasoningEffort = null, Guid? profileId = null, CancellationToken cancellationToken = default)
    {
        var job = await _dbContext.Jobs
            .Include(j => j.Statistics)
            .Include(j => j.PlanningStatistics)
            .Include(j => j.ExecutionStatistics)
            .FirstOrDefaultAsync(j => j.Id == id, cancellationToken);

        if (job == null)
        {
            return false;
        }

        var success = await ResetJobWithOptionsInternalAsync(job, providerId, modelId, reasoningEffort, profileId, cancellationToken);
        if (!success)
        {
            return false;
        }

        await _dbContext.SaveChangesAsync(cancellationToken);

        // Notify about status change
        if (_jobUpdateService != null)
        {
            try
            {
                await _jobUpdateService.NotifyJobStatusChanged(job.Id, job.Status.ToString());
                await _jobUpdateService.NotifyJobListChanged();
            }
            catch { }
        }

        _jobProcessingService?.TriggerProcessing();

        return true;
    }

    public async Task<int> RetrySelectedByProjectIdAsync(Guid projectId, IReadOnlyCollection<Guid> jobIds, CancellationToken cancellationToken = default)
    {
        if (jobIds.Count == 0)
        {
            return 0;
        }

        var jobs = await _dbContext.Jobs
            .Include(j => j.Statistics)
            .Include(j => j.PlanningStatistics)
            .Include(j => j.ExecutionStatistics)
            .Where(j => j.ProjectId == projectId && jobIds.Contains(j.Id)
                && (j.Status == JobStatus.Failed || j.Status == JobStatus.Cancelled || j.Status == JobStatus.Stalled))
            .ToListAsync(cancellationToken);

        if (jobs.Count == 0)
        {
            return 0;
        }

        var retriedJobs = new List<Job>();
        foreach (var job in jobs)
        {
            var success = await ResetJobWithOptionsInternalAsync(job, null, null, null, null, cancellationToken);
            if (success)
            {
                retriedJobs.Add(job);
            }
        }

        if (retriedJobs.Count == 0)
        {
            return 0;
        }

        await _dbContext.SaveChangesAsync(cancellationToken);

        if (_jobUpdateService != null)
        {
            foreach (var job in retriedJobs)
            {
                try
                {
                    await _jobUpdateService.NotifyJobStatusChanged(job.Id, job.Status.ToString());
                }
                catch { }
            }

            try
            {
                await _jobUpdateService.NotifyJobListChanged();
            }
            catch { }
        }

        _jobProcessingService?.TriggerProcessing();

        return retriedJobs.Count;
    }

    private async Task<bool> ResetJobWithOptionsInternalAsync(Job job, Guid? providerId, string? modelId, string? reasoningEffort, Guid? profileId, CancellationToken cancellationToken)
    {
        if (job.Status == JobStatus.Completed)
        {
            return false;
        }

        // What the retry runs on: the profile it names; else whatever provider, model or
        // reasoning it spells out (an older client); else the job's own profile again, so a plain
        // retry keeps the model and reasoning the job was given. A job from before jobs kept a
        // profile retries on the one its project builds with, as a new job there would; an
        // agent's job keeps the agent's settings.
        var spellsOutExecution = providerId.HasValue || !string.IsNullOrWhiteSpace(modelId) || !string.IsNullOrWhiteSpace(reasoningEffort);
        var profile = await ResolveJobProfileAsync(profileId, cancellationToken);
        if (profile == null && !spellsOutExecution)
        {
            profile = await ResolveJobProfileAsync(job.ProfileId, cancellationToken);
            if (profile == null)
            {
                profile = await ResolveBuildProfileAsync(job.ProjectId, cancellationToken);
            }
        }

        if (profile == null && providerId.HasValue && providerId.Value != job.ProviderId)
        {
            var provider = await _dbContext.Providers
                .FirstOrDefaultAsync(p => p.Id == providerId.Value && p.IsEnabled, cancellationToken);
            if (provider == null)
            {
                return false;
            }
            job.ProviderId = providerId.Value;
        }

        job.Status = JobStatus.New;
        job.CancellationRequested = false;
        job.StartedAt = null;
        job.CompletedAt = null;
        job.Output = null;
        job.ErrorMessage = null;
        job.CurrentActivity = null;
        job.LastActivityAt = null;
        job.WorkerInstanceId = null;
        job.LastHeartbeatAt = null;
        job.ProcessId = null;
        job.CommandUsed = null;
        job.PlanningCommandUsed = null;
        job.ExecutionCommandUsed = null;
        job.ConsoleOutput = null;
        job.GitDiff = null;
        job.GitCommitBefore = null;
        job.GitCommitHash = null;
        job.GitCheckpointStatus = GitCheckpointStatus.None;
        job.GitCheckpointBranch = null;
        job.GitCheckpointBaseBranch = null;
        job.GitCheckpointCommitHash = null;
        job.GitCheckpointReason = null;
        job.GitCheckpointCapturedAt = null;
        job.PullRequestNumber = null;
        job.PullRequestUrl = null;
        job.PullRequestCreatedAt = null;
        job.MergedAt = null;
        await KeepOrClearChainAsync(job, cancellationToken);
        job.SessionId = null;
        job.ModelUsed = modelId;
        job.ReasoningEffort = ProviderCapabilities.NormalizeReasoningEffort(reasoningEffort);
        ApplyResolvedProfile(job, profile);
        job.RetryCount++;
        job.ActiveExecutionIndex = 0;
        job.ExecutionPlan = null;
        job.LastSwitchAt = null;
        job.LastSwitchReason = null;
        JobRecoveryHelper.ClearRecoveryState(job, clearSessionId: true);
        job.InputTokens = null;
        job.OutputTokens = null;
        job.TotalCostUsd = null;
        job.ExecutionInputTokens = null;
        job.ExecutionOutputTokens = null;
        job.ExecutionCostUsd = null;

        var attempts = await _dbContext.JobProviderAttempts
            .Where(a => a.JobId == job.Id)
            .ToListAsync(cancellationToken);
        if (attempts.Count > 0)
        {
            _dbContext.JobProviderAttempts.RemoveRange(attempts);
        }

        await InitializeExecutionPlanAsync(job, cancellationToken);
        return true;
    }
}
