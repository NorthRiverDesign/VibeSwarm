using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Utilities;
using VibeSwarm.Shared.Validation;

namespace VibeSwarm.Shared.Data;

public class VibeSwarmDbContext : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>
{
	public VibeSwarmDbContext(DbContextOptions<VibeSwarmDbContext> options)
	: base(options)
	{
	}

	/// <summary>
	/// For the provider-specific subclasses that own the migrations
	/// (see Data/Migrations/ProviderMigrationContexts.cs). EF requires each context type
	/// to receive its own closed <see cref="DbContextOptions{TContext}"/>, which the
	/// public constructor above cannot accept.
	/// </summary>
	protected VibeSwarmDbContext(DbContextOptions options)
	: base(options)
	{
	}

	public DbSet<Provider> Providers { get; set; }
	public DbSet<ProviderModel> ProviderModels { get; set; }
	public DbSet<ProviderUsageRecord> ProviderUsageRecords { get; set; }
	public DbSet<ProviderUsageSummary> ProviderUsageSummaries { get; set; }
	public DbSet<ProviderNotice> ProviderNotices { get; set; }
	public DbSet<Project> Projects { get; set; }
	public DbSet<ProjectProvider> ProjectProviders { get; set; }
	public DbSet<ProjectEnvironment> ProjectEnvironments { get; set; }
	public DbSet<Credential> Credentials { get; set; }
	public DbSet<CredentialProject> CredentialProjects { get; set; }
	public DbSet<ProjectFolder> ProjectFolders { get; set; }
	public DbSet<ProjectLink> ProjectLinks { get; set; }
	public DbSet<ProjectRepository> ProjectRepositories { get; set; }
	public DbSet<FolderManagerReport> FolderManagerReports { get; set; }
	public DbSet<LeadReview> LeadReviews { get; set; }
	public DbSet<JobSchedule> JobSchedules { get; set; }
	public DbSet<JobTemplate> JobTemplates { get; set; }
	public DbSet<Job> Jobs { get; set; }
	public DbSet<JobStatistics> JobStatistics { get; set; }
	public DbSet<JobPlanningStatistics> JobPlanningStatistics { get; set; }
	public DbSet<JobExecutionStatistics> JobExecutionStatistics { get; set; }
	public DbSet<JobMessage> JobMessages { get; set; }
	public DbSet<JobMessageAttachment> JobMessageAttachments { get; set; }
	public DbSet<JobChangeSet> JobChangeSets { get; set; }
	public DbSet<JobProviderAttempt> JobProviderAttempts { get; set; }
	public DbSet<JobStep> JobSteps { get; set; }
	public DbSet<Skill> Skills { get; set; }
	public DbSet<Profile> Profiles { get; set; }
	public DbSet<Idea> Ideas { get; set; }
	public DbSet<IdeaAttachment> IdeaAttachments { get; set; }
	public DbSet<AppSettings> AppSettings { get; set; }
	public DbSet<CriticalErrorLogEntry> CriticalErrorLogs { get; set; }
	public DbSet<InferenceProvider> InferenceProviders { get; set; }
	public DbSet<InferenceModel> InferenceModels { get; set; }
	public DbSet<IterationLoop> IterationLoops { get; set; }
	public DbSet<SwarmRun> SwarmRuns { get; set; }
	public DbSet<SwarmRunProject> SwarmRunProjects { get; set; }
	public DbSet<SwarmRunAgent> SwarmRunAgents { get; set; }
	public DbSet<SwarmRunEvent> SwarmRunEvents { get; set; }
	public DbSet<PushSubscription> PushSubscriptions { get; set; }

	/// <summary>Stores ids as comma-separated text, so no provider-specific JSON support is needed.</summary>
	private static PropertyBuilder<List<Guid>?> StoreAsIdList(PropertyBuilder<List<Guid>?> property)
	{
		property
			.HasConversion(new ValueConverter<List<Guid>?, string?>(
				ids => CredentialIdList.Format(ids),
				value => CredentialIdList.Parse(value)))
			.Metadata.SetValueComparer(new ValueComparer<List<Guid>?>(
				(left, right) => CredentialIdList.AreEqual(left, right),
				ids => CredentialIdList.GetHashCode(ids),
				ids => ids == null ? null : ids.ToList()));
		return property;
	}

	// Compared and copied by value: a job's run fills these in where they are.
	private static void StoreAsJson(PropertyBuilder<List<JobRepository>?> property) => property
		.HasConversion(new ValueConverter<List<JobRepository>?, string?>(
			repositories => JobRepositoryList.Format(repositories),
			value => JobRepositoryList.Parse(value)))
		.Metadata.SetValueComparer(new ValueComparer<List<JobRepository>?>(
			(left, right) => JobRepositoryList.Format(left) == JobRepositoryList.Format(right),
			repositories => repositories == null ? 0 : repositories.Count,
			repositories => repositories == null ? null : repositories.Select(repository => repository.Clone()).ToList()));

	protected override void OnModelCreating(ModelBuilder modelBuilder)
	{
		base.OnModelCreating(modelBuilder);

		modelBuilder.Entity<ApplicationUser>(entity =>
		{
			entity.Property(e => e.ThemePreference)
				.HasConversion<string>()
				.HasMaxLength(20)
				.HasDefaultValue(ThemePreference.System);
		});

		modelBuilder.Entity<Provider>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
			entity.Property(e => e.Type).HasConversion<string>();
			entity.Property(e => e.ConnectionMode).HasConversion<string>();
			entity.Property(e => e.ExecutablePath).HasMaxLength(500);
			entity.Property(e => e.WorkingDirectory).HasMaxLength(500);
			entity.Property(e => e.ApiEndpoint).HasMaxLength(500);
			entity.Property(e => e.ApiKey).HasMaxLength(200);
			entity.Property(e => e.DefaultReasoningEffort).HasMaxLength(ValidationLimits.ReasoningEffortMaxLength);
			entity.Property(e => e.AdvisorModel).HasMaxLength(ValidationLimits.ProviderAdvisorModelMaxLength);
			entity.Property(e => e.ConfiguredLimitType).HasConversion<string>();
			entity.Property(e => e.MaxConcurrentJobs).HasDefaultValue(JobConcurrency.DefaultJobsPerProvider);
			entity.HasIndex(e => e.Name).IsUnique();
		});

		modelBuilder.Entity<ProviderModel>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.ModelId).IsRequired().HasMaxLength(200);
			entity.Property(e => e.DisplayName).HasMaxLength(200);
			entity.Property(e => e.Description).HasMaxLength(ValidationLimits.SkillDescriptionMaxLength);
			entity.HasOne(e => e.Provider)
	.WithMany(p => p.AvailableModels)
	.HasForeignKey(e => e.ProviderId)
	.OnDelete(DeleteBehavior.Cascade);
			entity.HasIndex(e => new { e.ProviderId, e.ModelId }).IsUnique();
		});

		modelBuilder.Entity<ProviderUsageRecord>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.ModelUsed).HasMaxLength(200);
			entity.Property(e => e.DetectedLimitType).HasConversion<string>();
			entity.Property(e => e.RawLimitMessage).HasMaxLength(1000);
			entity.Property(e => e.DetectedLimitWindowsJson).HasMaxLength(4000);
			entity.HasOne(e => e.Provider)
	.WithMany()
	.HasForeignKey(e => e.ProviderId)
	.OnDelete(DeleteBehavior.Cascade);
			entity.HasOne(e => e.Job)
	.WithMany()
	.HasForeignKey(e => e.JobId)
	.OnDelete(DeleteBehavior.SetNull);
			entity.HasIndex(e => e.ProviderId);
			entity.HasIndex(e => e.RecordedAt);
		});

		modelBuilder.Entity<ProviderUsageSummary>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.LimitType).HasConversion<string>();
			entity.Property(e => e.LimitMessage).HasMaxLength(500);
			entity.Property(e => e.LimitWindowsJson).HasMaxLength(4000);
			entity.Property(e => e.CliVersion).HasMaxLength(50);
			entity.Property(e => e.LastRateLimitMessage).HasMaxLength(500);
			entity.HasOne(e => e.Provider)
	.WithMany()
	.HasForeignKey(e => e.ProviderId)
	.OnDelete(DeleteBehavior.Cascade);
			entity.HasIndex(e => e.ProviderId).IsUnique();
		});

		modelBuilder.Entity<ProviderNotice>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.ProviderType).HasConversion<string>().HasMaxLength(50);
			entity.Property(e => e.Kind).HasConversion<string>().HasMaxLength(50);
			entity.Property(e => e.Message).IsRequired().HasMaxLength(ProviderNotice.MessageMaxLength);
			entity.Property(e => e.Source).HasMaxLength(ProviderNotice.SourceMaxLength);
			entity.Property(e => e.Fingerprint).IsRequired().HasMaxLength(ProviderNotice.FingerprintMaxLength);
			entity.Property(e => e.CliVersion).HasMaxLength(ProviderNotice.CliVersionMaxLength);
			entity.HasIndex(e => new { e.ProviderType, e.Fingerprint }).IsUnique();
		});

		modelBuilder.Entity<Project>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.Name).IsRequired().HasMaxLength(ValidationLimits.ProjectNameMaxLength);
			entity.Property(e => e.Description).HasMaxLength(ValidationLimits.ProjectDescriptionMaxLength);
			entity.Property(e => e.WorkingPath).IsRequired().HasMaxLength(ValidationLimits.ProjectWorkingPathMaxLength);
			entity.Property(e => e.GitHubRepository).HasMaxLength(ValidationLimits.ProjectGitHubRepositoryMaxLength);
			entity.Property(e => e.DefaultTargetBranch).HasMaxLength(ValidationLimits.ProjectDefaultTargetBranchMaxLength);
			entity.Property(e => e.DevelopmentBranch).HasMaxLength(ValidationLimits.ProjectBranchMaxLength);
			entity.Property(e => e.ReleaseBranch).HasMaxLength(ValidationLimits.ProjectBranchMaxLength);
			entity.Property(e => e.DeployError).HasMaxLength(ValidationLimits.ProjectDeployErrorMaxLength);
			entity.Property(e => e.ReviewModelId).HasMaxLength(ValidationLimits.ProjectPlanningModelIdMaxLength);
			entity.Property(e => e.ReviewReasoningEffort).HasMaxLength(ValidationLimits.ReasoningEffortMaxLength);
			entity.Property(e => e.LeadModelId).HasMaxLength(ValidationLimits.ProjectPlanningModelIdMaxLength);
			entity.Property(e => e.LeadReasoningEffort).HasMaxLength(ValidationLimits.ReasoningEffortMaxLength);
			entity.Property(e => e.LeadDirection).HasMaxLength(LeadReviewLimits.DirectionMaxLength);
			entity.Property(e => e.IdeaInferenceModelId).HasMaxLength(200);
			entity.Property(e => e.CommitSummaryInferenceModelId).HasMaxLength(200);
			entity.Property(e => e.PromptContext).HasMaxLength(ValidationLimits.ProjectPromptContextMaxLength);
			entity.Property(e => e.Memory).HasMaxLength(ValidationLimits.ProjectMemoryMaxLength);
			entity.Property(e => e.BuildCommand).HasMaxLength(500);
			entity.Property(e => e.TestCommand).HasMaxLength(500);
			entity.HasIndex(e => e.Name).IsUnique();
			entity.HasOne<ProjectFolder>()
				.WithMany()
				.HasForeignKey(e => e.FolderId)
				.OnDelete(DeleteBehavior.SetNull);
		});

		modelBuilder.Entity<ProjectFolder>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.Name).IsRequired().HasMaxLength(ValidationLimits.ProjectFolderNameMaxLength);
			entity.HasIndex(e => e.Name).IsUnique();
		});

		modelBuilder.Entity<LeadReview>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(20);
			entity.Property(e => e.Trigger).HasMaxLength(50);
			entity.Property(e => e.ProviderName).HasMaxLength(200);
			entity.Property(e => e.ModelId).HasMaxLength(ValidationLimits.ProjectPlanningModelIdMaxLength);
			entity.Property(e => e.Content).HasMaxLength(LeadReviewLimits.ContentMaxLength);
			entity.Property(e => e.Error).HasMaxLength(2000);
			entity.HasIndex(e => new { e.ProjectId, e.CreatedAt });
			entity.HasOne(e => e.Project)
				.WithMany()
				.HasForeignKey(e => e.ProjectId)
				.OnDelete(DeleteBehavior.Cascade);
		});

		modelBuilder.Entity<FolderManagerReport>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.Content).IsRequired().HasMaxLength(ValidationLimits.FolderManagerReportMaxLength);
			entity.Property(e => e.Notes).HasMaxLength(ValidationLimits.FolderManagerNotesMaxLength);
			entity.Property(e => e.ProjectNames).HasMaxLength(2000);
			entity.Property(e => e.ProviderName).HasMaxLength(200);
			entity.Property(e => e.ModelId).HasMaxLength(200);
			entity.Property(e => e.ProviderType).HasConversion<string>().HasMaxLength(50);
			entity.HasIndex(e => new { e.FolderId, e.CreatedAt });
			entity.HasOne<ProjectFolder>()
				.WithMany()
				.HasForeignKey(e => e.FolderId)
				.OnDelete(DeleteBehavior.Cascade);
		});

		modelBuilder.Entity<ProjectLink>(entity =>
		{
			entity.HasKey(e => new { e.ProjectId, e.LinkedProjectId });
			entity.HasOne<Project>()
				.WithMany(p => p.Links)
				.HasForeignKey(e => e.ProjectId)
				.OnDelete(DeleteBehavior.Cascade);
			entity.HasOne(e => e.LinkedProject)
				.WithMany()
				.HasForeignKey(e => e.LinkedProjectId)
				.OnDelete(DeleteBehavior.Cascade);
		});

		modelBuilder.Entity<ProjectRepository>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.Name).IsRequired().HasMaxLength(ValidationLimits.ProjectRepositoryNameMaxLength);
			entity.Property(e => e.Path).IsRequired().HasMaxLength(ValidationLimits.ProjectWorkingPathMaxLength);
			entity.Property(e => e.GitHubRepository).HasMaxLength(ValidationLimits.ProjectGitHubRepositoryMaxLength);
			entity.Property(e => e.Branch).HasMaxLength(ValidationLimits.ProjectBranchMaxLength);
			entity.Property(e => e.BuildCommand).HasMaxLength(500);
			entity.Property(e => e.TestCommand).HasMaxLength(500);
			entity.HasOne(e => e.Project)
				.WithMany(p => p.AdditionalRepositories)
				.HasForeignKey(e => e.ProjectId)
				.OnDelete(DeleteBehavior.Cascade);
			entity.HasIndex(e => new { e.ProjectId, e.SortOrder });
		});

		modelBuilder.Entity<ProjectProvider>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.HasOne(e => e.Project)
	.WithMany(p => p.ProviderSelections)
	.HasForeignKey(e => e.ProjectId)
	.OnDelete(DeleteBehavior.Cascade);
			entity.HasOne(e => e.Provider)
	.WithMany()
	.HasForeignKey(e => e.ProviderId)
	.OnDelete(DeleteBehavior.Cascade);
			entity.Property(e => e.PreferredModelId).HasMaxLength(200);
			entity.Property(e => e.PreferredReasoningEffort).HasMaxLength(ValidationLimits.ReasoningEffortMaxLength);
			entity.HasIndex(e => new { e.ProjectId, e.ProviderId }).IsUnique();
			entity.HasIndex(e => new { e.ProjectId, e.Priority });
		});

		modelBuilder.Entity<ProjectEnvironment>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.HasOne(e => e.Project)
	.WithMany(p => p.Environments)
			.HasForeignKey(e => e.ProjectId)
			.OnDelete(DeleteBehavior.Cascade);
			entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
			entity.Property(e => e.Description).HasMaxLength(1000);
			entity.Property(e => e.Url).IsRequired().HasMaxLength(1000);
			entity.Property(e => e.Type).HasConversion<string>();
			entity.Property(e => e.Stage).HasConversion<string>();
			entity.Property(e => e.UsernameCiphertext).HasMaxLength(4000);
			entity.Property(e => e.PasswordCiphertext).HasMaxLength(4000);
			entity.Property(e => e.TotpSecretCiphertext).HasMaxLength(4000);
			entity.HasIndex(e => new { e.ProjectId, e.Name }).IsUnique();
			entity.HasIndex(e => new { e.ProjectId, e.SortOrder });
		});

		modelBuilder.Entity<Credential>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.Name).IsRequired().HasMaxLength(Credential.NameMaxLength);
			entity.Property(e => e.Url).HasMaxLength(1000);
			entity.Property(e => e.Notes).HasMaxLength(Credential.NotesMaxLength);
			entity.Property(e => e.UsernameCiphertext).HasMaxLength(4000);
			entity.Property(e => e.PasswordCiphertext).HasMaxLength(4000);
			entity.Property(e => e.TotpSecretCiphertext).HasMaxLength(4000);
			entity.Property(e => e.ApiTokenCiphertext).HasMaxLength(8000);
			entity.HasIndex(e => e.Name).IsUnique();
			entity.HasMany(e => e.ProjectLinks)
				.WithOne()
				.HasForeignKey(link => link.CredentialId)
				.OnDelete(DeleteBehavior.Cascade);
		});

		// The projects whose jobs always get a credential. Deleting either side drops the link.
		modelBuilder.Entity<CredentialProject>(entity =>
		{
			entity.HasKey(e => new { e.CredentialId, e.ProjectId });
			entity.HasOne<Project>()
				.WithMany()
				.HasForeignKey(e => e.ProjectId)
				.OnDelete(DeleteBehavior.Cascade);
		});

		modelBuilder.Entity<JobSchedule>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.Prompt).IsRequired().HasMaxLength(ValidationLimits.JobSchedulePromptMaxLength);
			entity.Property(e => e.ModelId).HasMaxLength(ValidationLimits.JobScheduleModelIdMaxLength);
			entity.Property(e => e.ScheduleType).HasConversion<string>();
			entity.Property(e => e.Frequency).HasConversion<string>();
			entity.Property(e => e.WeeklyDay).HasConversion<string>();
			entity.Property(e => e.LastError).HasMaxLength(ValidationLimits.JobScheduleLastErrorMaxLength);
			entity.HasOne(e => e.Project)
				.WithMany()
				.HasForeignKey(e => e.ProjectId)
				.OnDelete(DeleteBehavior.Cascade);
			entity.HasOne(e => e.Provider)
				.WithMany()
				.HasForeignKey(e => e.ProviderId)
				.OnDelete(DeleteBehavior.SetNull);
			entity.HasOne(e => e.InferenceProvider)
				.WithMany()
				.HasForeignKey(e => e.InferenceProviderId)
				.OnDelete(DeleteBehavior.SetNull);
			entity.HasIndex(e => e.InferenceProviderId);
			entity.HasIndex(e => e.ProviderId);
			entity.HasIndex(e => new { e.IsEnabled, e.NextRunAtUtc });
			entity.HasIndex(e => new { e.ProjectId, e.IsEnabled });
		});

		modelBuilder.Entity<JobTemplate>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.Name).IsRequired().HasMaxLength(ValidationLimits.JobTemplateNameMaxLength);
			entity.Property(e => e.Description).HasMaxLength(ValidationLimits.JobTemplateDescriptionMaxLength);
			entity.Property(e => e.GoalPrompt).IsRequired().HasMaxLength(ValidationLimits.JobGoalPromptMaxLength);
			entity.Property(e => e.ModelId).HasMaxLength(ValidationLimits.JobTemplateModelIdMaxLength);
			entity.Property(e => e.ReasoningEffort).HasMaxLength(ValidationLimits.ReasoningEffortMaxLength);
			entity.Property(e => e.Branch).HasMaxLength(ValidationLimits.JobTemplateBranchMaxLength);
			entity.Property(e => e.TargetBranch).HasMaxLength(ValidationLimits.JobTemplateBranchMaxLength);
			entity.HasOne(e => e.Provider)
				.WithMany()
				.HasForeignKey(e => e.ProviderId)
				.OnDelete(DeleteBehavior.SetNull);
			entity.HasIndex(e => e.Name).IsUnique();
			entity.HasIndex(e => e.CreatedAt);
		});

		modelBuilder.Entity<Job>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.Title).HasMaxLength(200);
			entity.Property(e => e.GoalPrompt).IsRequired().HasMaxLength(ValidationLimits.JobGoalPromptMaxLength);
			entity.Property(e => e.AttachedFilesJson).HasMaxLength(4000);
			entity.Property(e => e.ModelUsed).HasMaxLength(200);
			entity.Property(e => e.ReasoningEffort).HasMaxLength(ValidationLimits.ReasoningEffortMaxLength);
			entity.Property(e => e.ProfileName).HasMaxLength(ValidationLimits.ProfileNameMaxLength);
			entity.Property(e => e.PlanningModelUsed).HasMaxLength(200);
			entity.Property(e => e.PlanningReasoningEffortUsed).HasMaxLength(ValidationLimits.ReasoningEffortMaxLength);
			entity.Property(e => e.BuildCheckedTreeHash).HasMaxLength(100);
			entity.Property(e => e.ReviewProviderName).HasMaxLength(200);
			entity.Property(e => e.ReviewNotes).HasMaxLength(8000);
			entity.Property(e => e.LastSwitchReason).HasMaxLength(200);
			entity.Property(e => e.Branch).HasMaxLength(250);
			entity.Property(e => e.TargetBranch).HasMaxLength(250);
			entity.Property(e => e.MergeFromBranch).HasMaxLength(250);
			entity.Property(e => e.GitCheckpointBranch).HasMaxLength(250);
			entity.Property(e => e.GitCheckpointBaseBranch).HasMaxLength(250);
			entity.Property(e => e.GitCheckpointCommitHash).HasMaxLength(100);
			entity.Property(e => e.WorkSnapshotCommit).HasMaxLength(100);
			entity.Property(e => e.GitCheckpointReason).HasMaxLength(500);
			entity.Property(e => e.SessionId).HasMaxLength(200);
			entity.Property(e => e.LastResumeFailureReason).HasMaxLength(1000);
			entity.Property(e => e.CommandUsed).HasMaxLength(4000);
			entity.Property(e => e.PlanningCommandUsed).HasMaxLength(4000);
			entity.Property(e => e.ExecutionCommandUsed).HasMaxLength(4000);
			entity.HasOne(e => e.PlanningProvider)
				.WithMany()
				.HasForeignKey(e => e.PlanningProviderId)
				.OnDelete(DeleteBehavior.SetNull);
			entity.HasOne(e => e.JobSchedule)
				.WithMany(schedule => schedule.Jobs)
				.HasForeignKey(e => e.JobScheduleId)
				.OnDelete(DeleteBehavior.SetNull);
			entity.HasOne(e => e.JobTemplate)
				.WithMany(template => template.Jobs)
				.HasForeignKey(e => e.JobTemplateId)
				.OnDelete(DeleteBehavior.SetNull);
			entity.HasOne(e => e.Project)
	.WithMany(p => p.Jobs)
	.HasForeignKey(e => e.ProjectId)
	.OnDelete(DeleteBehavior.Cascade);
			entity.HasOne(e => e.Provider)
	.WithMany()
	.HasForeignKey(e => e.ProviderId)
	.OnDelete(DeleteBehavior.Restrict);
			entity.Navigation(e => e.Statistics).AutoInclude();
			entity.Navigation(e => e.PlanningStatistics).AutoInclude();
			entity.Navigation(e => e.ExecutionStatistics).AutoInclude();
			entity.HasIndex(e => e.Status);
			entity.HasIndex(e => e.CreatedAt);
			entity.HasIndex(e => e.SwarmId);
			entity.HasIndex(e => new { e.JobScheduleId, e.ScheduledForUtc }).IsUnique();
			entity.Property(e => e.EnvironmentsJson).HasMaxLength(4000);
			// Null (the project's credentials, all its repositories) stays distinct from an empty list (none).
			StoreAsIdList(entity.Property(e => e.CredentialIds));
			entity.Property(e => e.CredentialIds).HasMaxLength(2000);
			entity.Property(e => e.CredentialNames).HasMaxLength(1000);
			StoreAsIdList(entity.Property(e => e.RepositoryIds)).HasMaxLength(1000);
			StoreAsJson(entity.Property(e => e.Repositories));
		});

		modelBuilder.Entity<JobStatistics>(entity =>
		{
			entity.HasKey(e => e.JobId);
			entity.HasOne(e => e.Job)
				.WithOne(job => job.Statistics)
				.HasForeignKey<JobStatistics>(e => e.JobId)
				.OnDelete(DeleteBehavior.Cascade);
		});

		modelBuilder.Entity<JobPlanningStatistics>(entity =>
		{
			entity.HasKey(e => e.JobId);
			entity.HasOne(e => e.Job)
				.WithOne(job => job.PlanningStatistics)
				.HasForeignKey<JobPlanningStatistics>(e => e.JobId)
				.OnDelete(DeleteBehavior.Cascade);
		});

		modelBuilder.Entity<JobExecutionStatistics>(entity =>
		{
			entity.HasKey(e => e.JobId);
			entity.HasOne(e => e.Job)
				.WithOne(job => job.ExecutionStatistics)
				.HasForeignKey<JobExecutionStatistics>(e => e.JobId)
				.OnDelete(DeleteBehavior.Cascade);
		});

		modelBuilder.Entity<JobMessage>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.Role).HasConversion<string>();
			entity.Property(e => e.Content).IsRequired();
			entity.Property(e => e.ToolName).HasMaxLength(200);
			entity.HasOne(e => e.Job)
	.WithMany(j => j.Messages)
	.HasForeignKey(e => e.JobId)
	.OnDelete(DeleteBehavior.Cascade);
			entity.HasIndex(e => e.JobId);
			entity.HasIndex(e => e.CreatedAt);
		});

		modelBuilder.Entity<JobMessageAttachment>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.FileName).IsRequired().HasMaxLength(ValidationLimits.IdeaAttachmentFileNameMaxLength);
			entity.Property(e => e.ContentType).HasMaxLength(ValidationLimits.IdeaAttachmentContentTypeMaxLength);
			entity.Property(e => e.RelativePath).IsRequired().HasMaxLength(ValidationLimits.IdeaAttachmentRelativePathMaxLength);
			entity.Ignore(e => e.IsImage);
			entity.HasOne(e => e.JobMessage)
				.WithMany(message => message.Attachments)
				.HasForeignKey(e => e.JobMessageId)
				.OnDelete(DeleteBehavior.Cascade);
			entity.HasIndex(e => e.JobMessageId);
		});

		modelBuilder.Entity<JobChangeSet>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.GitCommitHash).HasMaxLength(100);
			entity.Property(e => e.GitCommitBefore).HasMaxLength(100);
			entity.Property(e => e.WorkSnapshotCommit).HasMaxLength(100);
			entity.Property(e => e.PullRequestUrl).HasMaxLength(500);
			entity.Property(e => e.ModelUsed).HasMaxLength(200);
			StoreAsJson(entity.Property(e => e.Repositories));
			entity.HasOne(e => e.Job)
				.WithMany(j => j.ChangeSets)
				.HasForeignKey(e => e.JobId)
				.OnDelete(DeleteBehavior.Cascade);
			entity.HasIndex(e => e.JobId);
			entity.HasIndex(e => new { e.JobId, e.FollowUpIndex });
		});

		modelBuilder.Entity<JobProviderAttempt>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.ProviderName).HasMaxLength(100);
			entity.Property(e => e.ModelId).HasMaxLength(200);
			entity.Property(e => e.Reason).HasMaxLength(100);
			entity.HasOne(e => e.Job)
	.WithMany(j => j.ProviderAttempts)
	.HasForeignKey(e => e.JobId)
	.OnDelete(DeleteBehavior.Cascade);
			entity.HasIndex(e => e.JobId);
			entity.HasIndex(e => new { e.JobId, e.AttemptOrder });
		});

		modelBuilder.Entity<Skill>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
			entity.Property(e => e.Description).HasMaxLength(ValidationLimits.SkillDescriptionMaxLength);
			entity.Property(e => e.Content).IsRequired();
			entity.Property(e => e.SourceType).HasConversion<string>().HasMaxLength(32);
			entity.Property(e => e.SourceUri).HasMaxLength(500);
			entity.Property(e => e.SourceRef).HasMaxLength(100);
			entity.Property(e => e.StoragePath).HasMaxLength(1000);
			entity.Property(e => e.AllowedTools).HasMaxLength(2000);
			entity.HasIndex(e => e.Name).IsUnique();
		});

		// Settings and jobs point at a profile by id alone, as they do at providers: deleting a
		// profile moves each setting to its provider's default profile (ProfileService), and a
		// job keeps the id and the name it ran under.
		modelBuilder.Entity<Profile>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.Name).IsRequired().HasMaxLength(ValidationLimits.ProfileNameMaxLength);
			entity.Property(e => e.Description).HasMaxLength(ValidationLimits.ProfileDescriptionMaxLength);
			entity.Property(e => e.ModelId).HasMaxLength(ValidationLimits.ProjectPlanningModelIdMaxLength);
			entity.Property(e => e.ReasoningEffort).HasMaxLength(ValidationLimits.ReasoningEffortMaxLength);
			entity.HasOne(e => e.Provider)
				.WithMany()
				.HasForeignKey(e => e.ProviderId)
				.OnDelete(DeleteBehavior.Cascade);
			entity.HasOne(e => e.InferenceProvider)
				.WithMany()
				.HasForeignKey(e => e.InferenceProviderId)
				.OnDelete(DeleteBehavior.Cascade);
			entity.HasIndex(e => e.Name).IsUnique();
		});

		modelBuilder.Entity<JobStep>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.HasOne(e => e.Job)
				.WithMany(job => job.Steps)
				.HasForeignKey(e => e.JobId)
				.OnDelete(DeleteBehavior.Cascade);
			entity.Property(e => e.Title).IsRequired().HasMaxLength(JobStep.TitleMaxLength);
			entity.Property(e => e.Instructions).HasMaxLength(JobStep.TextMaxLength);
			entity.Property(e => e.DoneWhen).HasMaxLength(JobStep.SummaryMaxLength);
			entity.Property(e => e.Summary).HasMaxLength(JobStep.SummaryMaxLength);
			entity.Property(e => e.ReviewNotes).HasMaxLength(JobStep.TextMaxLength);
			entity.Property(e => e.SessionId).HasMaxLength(200);
			entity.Property(e => e.SnapshotCommit).HasMaxLength(64);
			StoreAsJson(entity.Property(e => e.Repositories));
			entity.HasIndex(e => new { e.JobId, e.Order });
		});

		modelBuilder.Entity<Idea>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.Description).IsRequired().HasMaxLength(ValidationLimits.IdeaDescriptionMaxLength);
			entity.Property(e => e.Specification).HasMaxLength(ValidationLimits.IdeaSpecificationMaxLength);
			StoreAsIdList(entity.Property(e => e.RepositoryIds)).HasMaxLength(1000);
			// Suggestions waiting for approval, and dismissed ones, stay out of every ordinary idea
			// query: the list, the queue, auto-pilot and counts. The Lead reads them with IgnoreQueryFilters.
			entity.HasQueryFilter(e => !e.NeedsApproval && e.DismissedAt == null);
			entity.HasIndex(e => new { e.ProjectId, e.NeedsApproval });
			entity.HasOne(e => e.Project)
	.WithMany(p => p.Ideas)
	.HasForeignKey(e => e.ProjectId)
	.OnDelete(DeleteBehavior.Cascade);
			entity.HasOne(e => e.Job)
	.WithMany()
	.HasForeignKey(e => e.JobId)
	.OnDelete(DeleteBehavior.SetNull);
			entity.HasIndex(e => e.ProjectId);
			entity.HasIndex(e => e.SortOrder);
			entity.HasIndex(e => e.CreatedAt);
		});

		modelBuilder.Entity<IdeaAttachment>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.FileName).IsRequired().HasMaxLength(ValidationLimits.IdeaAttachmentFileNameMaxLength);
			entity.Property(e => e.ContentType).HasMaxLength(ValidationLimits.IdeaAttachmentContentTypeMaxLength);
			entity.Property(e => e.RelativePath).IsRequired().HasMaxLength(ValidationLimits.IdeaAttachmentRelativePathMaxLength);
			// Matches the filter on Idea: an attachment is visible exactly when its idea is.
			entity.HasQueryFilter(e => !e.Idea!.NeedsApproval && e.Idea.DismissedAt == null);
			entity.HasOne(e => e.Idea)
				.WithMany(idea => idea.Attachments)
				.HasForeignKey(e => e.IdeaId)
				.OnDelete(DeleteBehavior.Cascade);
			entity.HasIndex(e => e.IdeaId);
		});

		modelBuilder.Entity<AppSettings>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.DefaultProjectsDirectory).HasMaxLength(1000);
			entity.Property(e => e.TimeZoneId).IsRequired().HasMaxLength(100).HasDefaultValue(DateTimeHelper.UtcTimeZoneId);
			entity.Property(e => e.EnablePromptStructuring).HasDefaultValue(true);
			entity.Property(e => e.InjectRepoMap).HasDefaultValue(true);
			entity.Property(e => e.InjectEfficiencyRules).HasDefaultValue(true);
			entity.Property(e => e.EnableCommitAttribution).HasDefaultValue(true);
			entity.Property(e => e.EnableHttps).HasDefaultValue(false);
			entity.Property(e => e.EnableBrowserTools).HasDefaultValue(true);
			entity.Property(e => e.KeepJobScreenshots).HasDefaultValue(true);
			entity.Property(e => e.InferenceAnswersAgentQuestions).HasDefaultValue(true);
			entity.Property(e => e.JobQueuePaused).HasDefaultValue(false);
			entity.Property(e => e.JobQueuePausedReason).HasMaxLength(ValidationLimits.JobQueuePausedReasonMaxLength);
			entity.Property(e => e.CriticalErrorLogRetentionDays).HasDefaultValue(global::VibeSwarm.Shared.Data.AppSettings.DefaultCriticalErrorLogRetentionDays);
			entity.Property(e => e.CriticalErrorLogMaxEntries).HasDefaultValue(global::VibeSwarm.Shared.Data.AppSettings.DefaultCriticalErrorLogMaxEntries);
			entity.Property(e => e.MaxConcurrentJobs).HasDefaultValue(JobConcurrency.DefaultTotalJobs);
			entity.Property(e => e.IdeaImplementationPromptTemplate).HasMaxLength(ValidationLimits.IdeaPromptTemplateMaxLength);
			entity.Property(e => e.ApprovedIdeaImplementationPromptTemplate).HasMaxLength(ValidationLimits.IdeaPromptTemplateMaxLength);
		});

		modelBuilder.Entity<CriticalErrorLogEntry>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.Source).IsRequired().HasMaxLength(ValidationLimits.CriticalErrorLogFieldMaxLength);
			entity.Property(e => e.Category).IsRequired().HasMaxLength(ValidationLimits.CriticalErrorLogFieldMaxLength);
			entity.Property(e => e.Severity).IsRequired().HasMaxLength(ValidationLimits.CriticalErrorLogFieldMaxLength);
			entity.Property(e => e.Message).IsRequired().HasMaxLength(ValidationLimits.CriticalErrorLogMessageMaxLength);
			entity.Property(e => e.Details).HasMaxLength(ValidationLimits.CriticalErrorLogDetailsMaxLength);
			entity.Property(e => e.TraceId).HasMaxLength(ValidationLimits.CriticalErrorLogTraceIdMaxLength);
			entity.Property(e => e.Url).HasMaxLength(ValidationLimits.CriticalErrorLogUrlMaxLength);
			entity.Property(e => e.UserAgent).HasMaxLength(ValidationLimits.CriticalErrorLogUserAgentMaxLength);
			entity.Property(e => e.RefreshAction).HasMaxLength(ValidationLimits.CriticalErrorLogFieldMaxLength);
			entity.Property(e => e.AdditionalDataJson).HasMaxLength(ValidationLimits.CriticalErrorLogMetadataMaxLength);
			entity.HasIndex(e => e.CreatedAt);
			entity.HasIndex(e => new { e.Source, e.CreatedAt });
		});

		modelBuilder.Entity<InferenceProvider>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
			entity.Property(e => e.ProviderType).HasConversion<string>();
			entity.Property(e => e.Endpoint).IsRequired().HasMaxLength(500);
			entity.Property(e => e.ApiKey).HasMaxLength(200);
			entity.Property(e => e.ManagementApiKey).HasMaxLength(200);
			entity.HasIndex(e => e.Name).IsUnique();
		});

		modelBuilder.Entity<InferenceModel>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.ModelId).IsRequired().HasMaxLength(200);
			entity.Property(e => e.DisplayName).HasMaxLength(200);
			entity.Property(e => e.ParameterSize).HasMaxLength(50);
			entity.Property(e => e.Family).HasMaxLength(100);
			entity.Property(e => e.QuantizationLevel).HasMaxLength(50);
			entity.Property(e => e.TaskType).IsRequired().HasMaxLength(100);
			entity.HasOne(e => e.InferenceProvider)
	.WithMany(p => p.Models)
	.HasForeignKey(e => e.InferenceProviderId)
	.OnDelete(DeleteBehavior.Cascade);
			entity.HasIndex(e => new { e.InferenceProviderId, e.ModelId, e.TaskType }).IsUnique();
		});

		modelBuilder.Entity<IterationLoop>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.Status).HasConversion<string>();
			entity.Property(e => e.ModelId).HasMaxLength(200);
			entity.Property(e => e.InferenceModelId).HasMaxLength(200);
			entity.Property(e => e.LastStopReason).HasMaxLength(500);
			entity.Property(e => e.StatusMessage).HasMaxLength(500);
			entity.HasOne(e => e.Project)
	.WithMany()
	.HasForeignKey(e => e.ProjectId)
	.OnDelete(DeleteBehavior.Cascade);
			entity.HasOne(e => e.CurrentJob)
	.WithMany()
	.HasForeignKey(e => e.CurrentJobId)
	.OnDelete(DeleteBehavior.SetNull);
			entity.HasIndex(e => e.ProjectId);
			entity.HasIndex(e => e.Status);
		});

		modelBuilder.Entity<SwarmRun>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(20);
			entity.Property(e => e.Refill).HasConversion<string>().HasMaxLength(20);
			entity.Property(e => e.Name).HasMaxLength(SwarmLimits.NameMaxLength);
			entity.Property(e => e.Goal).HasMaxLength(SwarmLimits.GoalMaxLength);
			entity.Property(e => e.StatusMessage).HasMaxLength(SwarmLimits.MessageMaxLength);
			entity.Property(e => e.StopReason).HasMaxLength(SwarmLimits.MessageMaxLength);
			entity.Property(e => e.CostUsd).HasPrecision(18, 6);
			entity.HasOne<Profile>()
				.WithMany()
				.HasForeignKey(e => e.ProfileId)
				.OnDelete(DeleteBehavior.SetNull);
			entity.HasMany(e => e.Projects)
				.WithOne()
				.HasForeignKey(e => e.SwarmRunId)
				.OnDelete(DeleteBehavior.Cascade);
			entity.HasMany(e => e.Agents)
				.WithOne()
				.HasForeignKey(e => e.SwarmRunId)
				.OnDelete(DeleteBehavior.Cascade);
			entity.HasIndex(e => e.Status);
		});

		modelBuilder.Entity<SwarmRunProject>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.Note).HasMaxLength(SwarmLimits.MessageMaxLength);
			entity.HasOne(e => e.Project)
				.WithMany()
				.HasForeignKey(e => e.ProjectId)
				.OnDelete(DeleteBehavior.Cascade);
			entity.HasIndex(e => new { e.SwarmRunId, e.ProjectId }).IsUnique();
		});

		modelBuilder.Entity<SwarmRunAgent>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.Title).HasMaxLength(SwarmLimits.TitleMaxLength);
			entity.Property(e => e.Outcome).HasConversion<string>().HasMaxLength(20);
			entity.HasOne<Project>()
				.WithMany()
				.HasForeignKey(e => e.ProjectId)
				.OnDelete(DeleteBehavior.Cascade);
			entity.HasOne<Job>()
				.WithMany()
				.HasForeignKey(e => e.JobId)
				.OnDelete(DeleteBehavior.SetNull);
			entity.HasIndex(e => new { e.SwarmRunId, e.Outcome });
			entity.HasIndex(e => e.JobId);
		});

		modelBuilder.Entity<SwarmRunEvent>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.Kind).HasConversion<string>().HasMaxLength(20);
			entity.Property(e => e.Message).HasMaxLength(SwarmLimits.MessageMaxLength);
			entity.Property(e => e.Detail).HasMaxLength(SwarmLimits.EventDetailMaxLength);
			// No navigation from the run: its rows ride along on every status poll, the log doesn't.
			entity.HasOne<SwarmRun>()
				.WithMany()
				.HasForeignKey(e => e.SwarmRunId)
				.OnDelete(DeleteBehavior.Cascade);
			entity.HasIndex(e => new { e.SwarmRunId, e.CreatedAt });
		});

		modelBuilder.Entity<PushSubscription>(entity =>
		{
			entity.HasKey(e => e.Id);
			entity.Property(e => e.Endpoint).IsRequired().HasMaxLength(PushSubscription.EndpointMaxLength);
			entity.Property(e => e.P256dh).IsRequired().HasMaxLength(200);
			entity.Property(e => e.Auth).IsRequired().HasMaxLength(100);
			entity.Property(e => e.DeviceName).HasMaxLength(100);
			entity.HasOne<ApplicationUser>()
	.WithMany()
	.HasForeignKey(e => e.UserId)
	.OnDelete(DeleteBehavior.Cascade);
			entity.HasIndex(e => e.Endpoint).IsUnique();
		});

		ApplyMySqlLongTextMapping(modelBuilder);
	}

	/// <summary>
	/// Maps long string columns to LONGTEXT on MySQL/MariaDB.
	/// </summary>
	/// <remarks>
	/// InnoDB caps a row at 65,535 bytes and utf8mb4 counts 4 bytes per character, so a
	/// single varchar(12000) consumes 48 KB of that budget. Without this, three tables
	/// exceed the limit outright and CREATE TABLE fails: AppSettings (~149 KB, three
	/// varchar(12000) prompt templates), Jobs (~111 KB) and CriticalErrorLogs (~66 KB).
	///
	/// LONGTEXT is stored off-page, so it costs only a pointer against the row limit.
	/// The MaxLength values are still enforced by EF's validation, so nothing is lost by
	/// widening the storage type.
	///
	/// Key, foreign key and indexed columns are deliberately skipped: MySQL cannot index a
	/// TEXT column without specifying a prefix length.
	/// </remarks>
	private void ApplyMySqlLongTextMapping(ModelBuilder modelBuilder)
	{
		const int LongTextThreshold = 1000;

		if (Database.ProviderName != "Pomelo.EntityFrameworkCore.MySql")
		{
			return;
		}

		foreach (var entityType in modelBuilder.Model.GetEntityTypes())
		{
			var indexedColumns = new HashSet<string>(StringComparer.Ordinal);

			foreach (var index in entityType.GetIndexes())
			{
				indexedColumns.UnionWith(index.Properties.Select(property => property.Name));
			}
			foreach (var key in entityType.GetKeys())
			{
				indexedColumns.UnionWith(key.Properties.Select(property => property.Name));
			}
			foreach (var foreignKey in entityType.GetForeignKeys())
			{
				indexedColumns.UnionWith(foreignKey.Properties.Select(property => property.Name));
			}

			foreach (var property in entityType.GetProperties())
			{
				// A value stored as text through a converter (Job.CredentialIds) counts as a string.
				if ((property.GetValueConverter()?.ProviderClrType ?? property.ClrType) != typeof(string)
					|| indexedColumns.Contains(property.Name)
					|| property.GetMaxLength() is not >= LongTextThreshold)
				{
					continue;
				}

				property.SetColumnType("longtext");
			}
		}
	}
}
