using System.Data;
using System.Globalization;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Metadata;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;
using VibeSwarm.Web.Safety;

namespace VibeSwarm.Web.Services;

public class DatabaseService : IDatabaseService
{
	private static readonly MethodInfo LoadEntitiesMethod = typeof(DatabaseService)
		.GetMethod(nameof(LoadEntitiesAsyncCore), BindingFlags.NonPublic | BindingFlags.Static)!;
	private static readonly MethodInfo AddEntitiesMethod = typeof(DatabaseService)
		.GetMethod(nameof(AddEntitiesAsyncCore), BindingFlags.NonPublic | BindingFlags.Static)!;
	private static readonly MethodInfo HasAnyEntitiesMethod = typeof(DatabaseService)
		.GetMethod(nameof(HasAnyEntitiesAsyncCore), BindingFlags.NonPublic | BindingFlags.Static)!;

	private readonly VibeSwarmDbContext _db;
	private readonly ICriticalErrorLogService _criticalErrorLogService;
	private readonly IDatabaseRuntimeConfigurationStore _runtimeConfigurationStore;

	public DatabaseService(
		VibeSwarmDbContext db,
		ICriticalErrorLogService criticalErrorLogService,
		IDatabaseRuntimeConfigurationStore runtimeConfigurationStore)
	{
		_db = db;
		_criticalErrorLogService = criticalErrorLogService;
		_runtimeConfigurationStore = runtimeConfigurationStore;
	}

	public async Task<DatabaseExportDto> ExportAsync(CancellationToken ct = default)
	{
		var settings = await _db.AppSettings.OrderBy(s => s.Id).FirstOrDefaultAsync(ct);

		var projects = await _db.Projects
			.Include(p => p.Ideas)
			.Include(p => p.Environments)
			.Include(p => p.AdditionalRepositories)
			.OrderBy(p => p.Name)
			.ToListAsync(ct);

		var skills = await _db.Skills
			.OrderBy(s => s.Name)
			.ToListAsync(ct);

		var profiles = await _db.Profiles
			.Include(profile => profile.Provider)
			.Include(profile => profile.InferenceProvider)
			.OrderBy(profile => profile.Name)
			.ToListAsync(ct);

		var schedules = await _db.JobSchedules
			.Include(s => s.Project)
			.Include(s => s.Provider)
			.OrderBy(s => s.CreatedAt)
			.ToListAsync(ct);

		return new DatabaseExportDto
		{
			ExportedAt = DateTime.UtcNow,
			Settings = settings == null ? null : new AppSettingsExportDto
			{
				DefaultProjectsDirectory = settings.DefaultProjectsDirectory,
				TimeZoneId = settings.TimeZoneId,
				EnablePromptStructuring = settings.EnablePromptStructuring,
				InjectRepoMap = settings.InjectRepoMap,
				InjectEfficiencyRules = settings.InjectEfficiencyRules,
				EnableCommitAttribution = settings.EnableCommitAttribution,
				EnableHttps = settings.EnableHttps,
				EnableBrowserTools = settings.EnableBrowserTools,
				KeepJobScreenshots = settings.KeepJobScreenshots,
				InferenceAnswersAgentQuestions = settings.InferenceAnswersAgentQuestions,
				CriticalErrorLogRetentionDays = settings.CriticalErrorLogRetentionDays,
				CriticalErrorLogMaxEntries = settings.CriticalErrorLogMaxEntries,
				MaxConcurrentJobs = settings.MaxConcurrentJobs,
			},
			Projects = projects.Select(p => new ProjectExportDto
			{
				Name = p.Name,
				Description = p.Description,
				WorkingPath = p.WorkingPath,
				GitHubRepository = p.GitHubRepository,
				AutoCommitMode = p.AutoCommitMode,
				GitChangeDeliveryMode = p.GitChangeDeliveryMode,
				DefaultTargetBranch = p.DefaultTargetBranch,
				DevelopmentBranch = p.DevelopmentBranch,
				ReleaseBranch = p.ReleaseBranch,
				AutoDeployEnabled = p.AutoDeployEnabled,
				AutoDeployTrigger = p.AutoDeployTrigger,
				AutoDeployFrequency = p.AutoDeployFrequency,
				AutoDeployHour = p.AutoDeployHour,
				AutoDeployMinute = p.AutoDeployMinute,
				AutoDeployWeeklyDay = p.AutoDeployWeeklyDay,
				TeamEnabled = p.TeamEnabled,
				PromptContext = p.PromptContext,
				IdeasAutoCommit = p.IdeasAutoCommit,
				IdeasProcessingProviderId = p.IdeasProcessingProviderId,
				IdeasProcessingModelId = p.IdeasProcessingModelId,
				BuildVerificationEnabled = p.BuildVerificationEnabled,
				BuildCommand = p.BuildCommand,
				TestCommand = p.TestCommand,
				IsActive = p.IsActive,
				Repositories = p.AdditionalRepositories
					.OrderBy(r => r.SortOrder)
					.Select(r => new RepositoryExportDto
					{
						Name = r.Name,
						Path = r.Path,
						GitHubRepository = r.GitHubRepository,
						Branch = r.Branch,
						BuildCommand = r.BuildCommand,
						TestCommand = r.TestCommand,
					}).ToList(),
				Ideas = p.Ideas
					.OrderBy(i => i.SortOrder)
					.Select(i => new IdeaExportDto
					{
						Description = i.Description,
						Specification = i.Specification,
						SortOrder = i.SortOrder,
					}).ToList(),
				Environments = p.Environments
					.OrderBy(e => e.SortOrder)
					.Select(e => new EnvironmentExportDto
					{
						Name = e.Name,
						Description = e.Description,
						Url = e.Url,
						Type = e.Type,
						Stage = e.Stage,
						IsPrimary = e.IsPrimary,
						IsEnabled = e.IsEnabled,
						SortOrder = e.SortOrder,
					}).ToList(),
			}).ToList(),
			Skills = skills.Select(s => new SkillExportDto
			{
				Name = s.Name,
				Description = s.Description,
				Content = s.Content,
				IsEnabled = s.IsEnabled,
			}).ToList(),
			Profiles = profiles
				.Where(profile => profile.Provider != null || profile.InferenceProvider != null)
				.Select(profile => new ProfileExportDto
				{
					Name = profile.Name,
					Description = profile.Description,
					ProviderName = profile.Provider?.Name ?? string.Empty,
					InferenceProviderName = profile.InferenceProvider?.Name,
					ModelId = profile.ModelId,
					ReasoningEffort = profile.ReasoningEffort,
					IsProviderDefault = profile.IsProviderDefault,
				}).ToList(),
			Schedules = schedules
				.Where(s => s.Project != null && s.Provider != null)
				.Select(s => new ScheduleExportDto
				{
					ProjectName = s.Project!.Name,
					ProviderName = s.Provider!.Name,
					Prompt = s.Prompt,
					ModelId = s.ModelId,
					Frequency = s.Frequency,
					HourUtc = s.HourUtc,
					MinuteUtc = s.MinuteUtc,
					WeeklyDay = s.WeeklyDay,
					DayOfMonth = s.DayOfMonth,
					IsEnabled = s.IsEnabled,
				}).ToList(),
		};
	}

	public async Task<DatabaseImportResult> ImportAsync(DatabaseExportDto export, CancellationToken ct = default)
	{
		var result = new DatabaseImportResult();

		// Import skills
		var existingSkillNames = await _db.Skills.Select(s => s.Name).ToHashSetAsync(ct);

		foreach (var skillDto in export.Skills)
		{
			if (string.IsNullOrWhiteSpace(skillDto.Name))
				continue;

			if (existingSkillNames.Contains(skillDto.Name))
			{
				result.Skipped.Add($"Skill '{skillDto.Name}' already exists");
			}
			else
			{
				var skill = new Skill
				{
					Id = Guid.NewGuid(),
					Name = skillDto.Name,
					Description = skillDto.Description,
					Content = skillDto.Content,
					IsEnabled = skillDto.IsEnabled,
					CreatedAt = DateTime.UtcNow,
				};
				_db.Skills.Add(skill);
				result.Imported.Add($"Skill '{skillDto.Name}'");
			}
		}

		await _db.SaveChangesAsync(ct);

		// Import projects (with ideas and environments)
		var existingProjectNames = await _db.Projects.Select(p => p.Name).ToHashSetAsync(ct);

		foreach (var projectDto in export.Projects)
		{
			if (string.IsNullOrWhiteSpace(projectDto.Name))
				continue;

			if (existingProjectNames.Contains(projectDto.Name))
			{
				result.Skipped.Add($"Project '{projectDto.Name}' already exists");

				// Still check for new ideas on the existing project
				var existingProject = await _db.Projects
					.Include(p => p.Ideas)
					.FirstAsync(p => p.Name == projectDto.Name, ct);

				var existingDescriptions = existingProject.Ideas
					.Select(i => i.Description)
					.ToHashSet(StringComparer.Ordinal);

				var newIdeas = projectDto.Ideas
					.Where(i => !string.IsNullOrWhiteSpace(i.Description) && !existingDescriptions.Contains(i.Description))
					.ToList();

				foreach (var ideaDto in newIdeas)
				{
					_db.Ideas.Add(new Idea
					{
						Id = Guid.NewGuid(),
						ProjectId = existingProject.Id,
						Description = ideaDto.Description,
						Specification = ideaDto.Specification,
						SortOrder = ideaDto.SortOrder,
						CreatedAt = DateTime.UtcNow,
					});
					result.Imported.Add($"Idea '{TruncateLabel(ideaDto.Description)}' for project '{projectDto.Name}'");
				}

				continue;
			}

			var project = new Project
			{
				Id = Guid.NewGuid(),
				Name = projectDto.Name,
				Description = projectDto.Description,
				WorkingPath = projectDto.WorkingPath,
				GitHubRepository = projectDto.GitHubRepository,
				AutoCommitMode = projectDto.AutoCommitMode,
				GitChangeDeliveryMode = projectDto.GitChangeDeliveryMode,
				DefaultTargetBranch = projectDto.DefaultTargetBranch,
				DevelopmentBranch = projectDto.DevelopmentBranch,
				ReleaseBranch = projectDto.ReleaseBranch,
				AutoDeployEnabled = projectDto.AutoDeployEnabled,
				AutoDeployTrigger = projectDto.AutoDeployTrigger,
				AutoDeployFrequency = projectDto.AutoDeployFrequency,
				AutoDeployHour = projectDto.AutoDeployHour,
				AutoDeployMinute = projectDto.AutoDeployMinute,
				AutoDeployWeeklyDay = projectDto.AutoDeployWeeklyDay,
				TeamEnabled = projectDto.TeamEnabled,
				PromptContext = projectDto.PromptContext,
				IdeasAutoCommit = projectDto.IdeasAutoCommit,
				IdeasProcessingProviderId = projectDto.IdeasProcessingProviderId,
				IdeasProcessingModelId = projectDto.IdeasProcessingModelId,
				BuildVerificationEnabled = projectDto.BuildVerificationEnabled,
				BuildCommand = projectDto.BuildCommand,
				TestCommand = projectDto.TestCommand,
				IsActive = projectDto.IsActive,
				CreatedAt = DateTime.UtcNow,
			};

			foreach (var ideaDto in projectDto.Ideas.Where(i => !string.IsNullOrWhiteSpace(i.Description)))
			{
				project.Ideas.Add(new Idea
				{
					Id = Guid.NewGuid(),
					ProjectId = project.Id,
					Description = ideaDto.Description,
					Specification = ideaDto.Specification,
					SortOrder = ideaDto.SortOrder,
					CreatedAt = DateTime.UtcNow,
				});
			}

			foreach (var envDto in projectDto.Environments.Where(e => !string.IsNullOrWhiteSpace(e.Name)))
			{
				project.Environments.Add(new ProjectEnvironment
				{
					Id = Guid.NewGuid(),
					ProjectId = project.Id,
					Name = envDto.Name,
					Description = envDto.Description,
					Url = envDto.Url,
					Type = envDto.Type,
					Stage = envDto.Stage,
					IsPrimary = envDto.IsPrimary,
					IsEnabled = envDto.IsEnabled,
					SortOrder = envDto.SortOrder,
					CreatedAt = DateTime.UtcNow,
				});
			}

			foreach (var (repositoryDto, index) in projectDto.Repositories.Where(r => !string.IsNullOrWhiteSpace(r.Path)).Select((r, index) => (r, index)))
			{
				project.AdditionalRepositories.Add(new ProjectRepository
				{
					Id = Guid.NewGuid(),
					ProjectId = project.Id,
					Name = repositoryDto.Name,
					Path = repositoryDto.Path,
					GitHubRepository = repositoryDto.GitHubRepository,
					Branch = repositoryDto.Branch,
					BuildCommand = repositoryDto.BuildCommand,
					TestCommand = repositoryDto.TestCommand,
					SortOrder = index,
				});
			}

			_db.Projects.Add(project);
			result.Imported.Add($"Project '{projectDto.Name}' ({projectDto.Ideas.Count} ideas, {projectDto.Environments.Count} environments)");
		}

		await _db.SaveChangesAsync(ct);
		// An export can't vouch for code, so imported projects start protected.
		await ProjectSafetyService.LoadCheckoutsAsync(_db, ct);

		// Import schedules (require matching project and provider by name)
		var projectsByName = await _db.Projects.ToDictionaryAsync(p => p.Name, p => p, ct);
		var providersByName = await _db.Providers.ToDictionaryAsync(p => p.Name, p => p, ct);

		// Import profiles (require a matching provider by name). A provider keeps one default
		// profile, so an exported default arrives as an ordinary profile when it has one already.
		var existingProfileNames = (await _db.Profiles.Select(profile => profile.Name).ToListAsync(ct))
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		var inferenceProvidersByName = (await _db.InferenceProviders.ToListAsync(ct))
			.GroupBy(provider => provider.Name, StringComparer.OrdinalIgnoreCase)
			.ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
		foreach (var profileDto in export.Profiles ?? [])
		{
			if (string.IsNullOrWhiteSpace(profileDto.Name))
			{
				continue;
			}

			if (existingProfileNames.Contains(profileDto.Name))
			{
				result.Skipped.Add($"Profile '{profileDto.Name}' already exists");
				continue;
			}

			Guid? providerId = null;
			Guid? inferenceProviderId = null;
			string? reasoningEffort = null;
			if (!string.IsNullOrWhiteSpace(profileDto.InferenceProviderName))
			{
				if (!inferenceProvidersByName.TryGetValue(profileDto.InferenceProviderName, out var inferenceProvider))
				{
					result.Errors.Add($"Profile '{profileDto.Name}' skipped: inference provider '{profileDto.InferenceProviderName}' not found");
					continue;
				}

				inferenceProviderId = inferenceProvider.Id;
			}
			else
			{
				if (!providersByName.TryGetValue(profileDto.ProviderName, out var profileProvider))
				{
					result.Errors.Add($"Profile '{profileDto.Name}' skipped: provider '{profileDto.ProviderName}' not found");
					continue;
				}

				providerId = profileProvider.Id;
				reasoningEffort = ProviderCapabilities.SupportsReasoningEffort(profileProvider, profileDto.ReasoningEffort)
					? ProviderCapabilities.NormalizeReasoningEffort(profileDto.ReasoningEffort)
					: null;
			}

			var becomesDefault = profileDto.IsProviderDefault
				&& !await _db.Profiles.AnyAsync(profile => profile.IsProviderDefault
					&& profile.ProviderId == providerId && profile.InferenceProviderId == inferenceProviderId, ct);

			// Project settings only take a model the provider lists, so an unknown one falls back to the default.
			var profileModelId = string.IsNullOrWhiteSpace(profileDto.ModelId) ? null : profileDto.ModelId.Trim();
			if (profileModelId != null && !(providerId is Guid codingId
				? await _db.ProviderModels.AnyAsync(model => model.ProviderId == codingId && model.IsAvailable && model.ModelId == profileModelId, ct)
				: await _db.InferenceModels.AnyAsync(model => model.InferenceProviderId == inferenceProviderId && model.IsAvailable && model.ModelId == profileModelId, ct)))
			{
				profileModelId = null;
			}

			_db.Profiles.Add(new Profile
			{
				Id = Guid.NewGuid(),
				Name = profileDto.Name.Trim(),
				Description = profileDto.Description,
				ProviderId = providerId,
				InferenceProviderId = inferenceProviderId,
				ModelId = profileModelId,
				ReasoningEffort = reasoningEffort,
				IsProviderDefault = becomesDefault,
				CreatedAt = DateTime.UtcNow,
			});
			existingProfileNames.Add(profileDto.Name);
			result.Imported.Add($"Profile '{profileDto.Name}'");
		}

		foreach (var scheduleDto in export.Schedules)
		{
			if (!projectsByName.TryGetValue(scheduleDto.ProjectName, out var project))
			{
				result.Errors.Add($"Schedule skipped: project '{scheduleDto.ProjectName}' not found");
				continue;
			}

			if (!providersByName.TryGetValue(scheduleDto.ProviderName, out var provider))
			{
				result.Errors.Add($"Schedule skipped: provider '{scheduleDto.ProviderName}' not found");
				continue;
			}

			var duplicate = await _db.JobSchedules.AnyAsync(s =>
				s.ProjectId == project.Id &&
				s.ProviderId == provider.Id &&
				s.Prompt == scheduleDto.Prompt &&
				s.Frequency == scheduleDto.Frequency, ct);

			if (duplicate)
			{
				result.Skipped.Add($"Schedule for '{scheduleDto.ProjectName}' ({scheduleDto.Frequency}) already exists");
				continue;
			}

			var schedule = new JobSchedule
			{
				Id = Guid.NewGuid(),
				ProjectId = project.Id,
				ProviderId = provider.Id,
				Prompt = scheduleDto.Prompt,
				ModelId = scheduleDto.ModelId,
				Frequency = scheduleDto.Frequency,
				HourUtc = scheduleDto.HourUtc,
				MinuteUtc = scheduleDto.MinuteUtc,
				WeeklyDay = scheduleDto.WeeklyDay,
				DayOfMonth = scheduleDto.DayOfMonth,
				IsEnabled = scheduleDto.IsEnabled,
				CreatedAt = DateTime.UtcNow,
				NextRunAtUtc = DateTime.UtcNow,
			};

			_db.JobSchedules.Add(schedule);
			result.Imported.Add($"Schedule for '{scheduleDto.ProjectName}' ({scheduleDto.Frequency})");
		}

		await _db.SaveChangesAsync(ct);

		// Import settings (optional — only if present in export)
		if (export.Settings != null)
		{
			var existing = await _db.AppSettings.OrderBy(s => s.Id).FirstOrDefaultAsync(ct);
			if (existing != null)
			{
				result.Skipped.Add("App settings already configured — not overwritten");
			}
			else
			{
				_db.AppSettings.Add(new AppSettings
				{
					Id = Guid.NewGuid(),
					DefaultProjectsDirectory = export.Settings.DefaultProjectsDirectory,
					TimeZoneId = export.Settings.TimeZoneId ?? "UTC",
					EnablePromptStructuring = export.Settings.EnablePromptStructuring,
					InjectRepoMap = export.Settings.InjectRepoMap,
					InjectEfficiencyRules = export.Settings.InjectEfficiencyRules,
					EnableCommitAttribution = export.Settings.EnableCommitAttribution,
					EnableHttps = export.Settings.EnableHttps,
					EnableBrowserTools = export.Settings.EnableBrowserTools,
					KeepJobScreenshots = export.Settings.KeepJobScreenshots,
					InferenceAnswersAgentQuestions = export.Settings.InferenceAnswersAgentQuestions,
					CriticalErrorLogRetentionDays = export.Settings.CriticalErrorLogRetentionDays,
					CriticalErrorLogMaxEntries = export.Settings.CriticalErrorLogMaxEntries,
					MaxConcurrentJobs = JobConcurrency.Normalize(export.Settings.MaxConcurrentJobs),
					UpdatedAt = DateTime.UtcNow,
				});
				await _db.SaveChangesAsync(ct);
				result.Imported.Add("App settings");
			}
		}

		// An export names profiles but not which setting used which, so imported settings are
		// matched to the profile holding their values.
		await ProfileService.EnsureSettingsHaveProfilesAsync(_db, ct);

		return result;
	}

	public Task<DatabaseConfigurationInfo> GetConfigurationAsync(CancellationToken ct = default)
	{
		var currentProvider = GetProvider();
		var currentConnectionString = _db.Database.GetConnectionString();
		var runtimeConfiguration = _runtimeConfigurationStore.Load();
		var hasEnvironmentOverride = HasEnvironmentOverride();
		var pendingConfiguration = GetPendingConfiguration(runtimeConfiguration, currentProvider, currentConnectionString);

		return Task.FromResult(new DatabaseConfigurationInfo
		{
			Provider = currentProvider,
			ConnectionStringPreview = BuildConnectionStringPreview(currentProvider, currentConnectionString),
			ConfigurationSource = hasEnvironmentOverride
				? "Environment variables"
				: runtimeConfiguration != null
					? "Runtime database config file"
					: "Application configuration",
			RuntimeConfigurationPath = _runtimeConfigurationStore.ConfigurationPath,
			HasEnvironmentOverride = hasEnvironmentOverride,
			CanUpdateConfiguration = !hasEnvironmentOverride,
			PendingProvider = pendingConfiguration?.Provider,
			PendingConnectionStringPreview = pendingConfiguration == null
				? null
				: BuildConnectionStringPreview(pendingConfiguration.Provider ?? currentProvider, pendingConfiguration.ConnectionString)
		});
	}

	public async Task<DatabaseStorageSummary> GetStorageSummaryAsync(CancellationToken ct = default)
	{
		var provider = GetProvider();
		var retentionCutoff = DateTime.UtcNow.AddDays(-DatabaseMaintenanceDefaults.HistoryRetentionDays);
		var sizeDetails = await GetCurrentSizeDetailsAsync(provider, ct);

		return new DatabaseStorageSummary
		{
			Provider = provider,
			Location = GetDatabaseLocation(provider),
			TotalSizeBytes = sizeDetails.TotalSizeBytes,
			DataFileSizeBytes = sizeDetails.DataFileSizeBytes,
			WalFileSizeBytes = sizeDetails.WalFileSizeBytes,
			SharedMemoryFileSizeBytes = sizeDetails.SharedMemoryFileSizeBytes,
			JobsCount = await _db.Jobs.CountAsync(ct),
			JobMessagesCount = await _db.JobMessages.CountAsync(ct),
			ProviderUsageRecordsCount = await _db.ProviderUsageRecords.CountAsync(ct),
			CriticalErrorLogsCount = await _db.CriticalErrorLogs.CountAsync(ct),
			FinishedJobsOlderThanRetentionCount = await FinishedJobsOlderThan(retentionCutoff).CountAsync(ct),
			ProviderUsageRecordsOlderThanRetentionCount = await _db.ProviderUsageRecords.CountAsync(
				record => record.RecordedAt < retentionCutoff,
				ct),
			SupportsCompaction = provider is "sqlite" or "mysql",
			MeasuredAtUtc = DateTime.UtcNow
		};
	}

	public async Task<DatabaseMigrationResult> MigrateAsync(DatabaseMigrationRequest request, CancellationToken ct = default)
	{
		ArgumentNullException.ThrowIfNull(request);

		if (HasEnvironmentOverride())
		{
			throw new InvalidOperationException(
				"Database migration is disabled while DATABASE_PROVIDER or ConnectionStrings__Default is set as an environment variable. " +
				"Clear the environment override and try again.");
		}

		var targetProvider = DataServiceExtensions.ResolveProviderName(request.Provider);
		var targetConnectionString = NormalizeTargetConnectionString(targetProvider, request.ConnectionString);
		var currentProvider = GetProvider();
		var currentConnectionString = _db.Database.GetConnectionString();

		if (MatchesCurrentDatabase(targetProvider, targetConnectionString, currentProvider, currentConnectionString))
		{
			throw new InvalidOperationException("Choose a different target database before starting a migration.");
		}

		// Built through the migration factory so the target gets the schema for its own
		// provider; VibeSwarmDbContext owns no migrations and would create nothing.
		await using var targetDb = DataServiceExtensions.CreateMigrationContext(
			targetConnectionString,
			targetProvider);
		await targetDb.Database.MigrateAsync(ct);

		if (await HasExistingApplicationDataAsync(targetDb, ct))
		{
			throw new InvalidOperationException(
				"The target database already contains VibeSwarm data. Choose an empty database for migration.");
		}

		var copySummary = await CopyAllDataAsync(_db, targetDb, ct);
		await _runtimeConfigurationStore.SaveAsync(new DatabaseRuntimeConfiguration
		{
			Provider = targetProvider,
			ConnectionString = targetConnectionString
		}, ct);

		return new DatabaseMigrationResult
		{
			Provider = targetProvider,
			ConnectionStringPreview = BuildConnectionStringPreview(targetProvider, targetConnectionString),
			CopiedTableCount = copySummary.TableCount,
			CopiedRowCount = copySummary.RowCount,
			Message = $"Copied {copySummary.RowCount} row(s) across {copySummary.TableCount} table(s). Restart VibeSwarm to begin using the {GetProviderDisplayName(targetProvider)} database."
		};
	}

	public async Task<DatabaseMaintenanceResult> RunMaintenanceAsync(DatabaseMaintenanceRequest request, CancellationToken ct = default)
	{
		ArgumentNullException.ThrowIfNull(request);

		var provider = GetProvider();
		var sizeBefore = await GetCurrentSizeDetailsAsync(provider, ct);
		var result = request.Operation switch
		{
			DatabaseMaintenanceOperation.ApplyCriticalErrorLogRetention => await ApplyCriticalErrorLogRetentionAsync(ct),
			DatabaseMaintenanceOperation.DeleteFinishedJobsOlderThanRetention => await DeleteFinishedJobsOlderThanRetentionAsync(ct),
			DatabaseMaintenanceOperation.DeleteProviderUsageOlderThanRetention => await DeleteProviderUsageOlderThanRetentionAsync(ct),
			DatabaseMaintenanceOperation.CompactDatabase => await CompactDatabaseAsync(provider, ct),
			_ => throw new InvalidOperationException($"Unsupported maintenance operation '{request.Operation}'.")
		};

		var sizeAfter = await GetCurrentSizeDetailsAsync(provider, ct);
		result.Operation = request.Operation;
		result.SizeBeforeBytes = sizeBefore.TotalSizeBytes;
		result.SizeAfterBytes = sizeAfter.TotalSizeBytes;
		return result;
	}

	private static string TruncateLabel(string text, int maxLength = 50)
		=> text.Length <= maxLength ? text : text[..maxLength] + "…";

	private async Task<DatabaseMaintenanceResult> ApplyCriticalErrorLogRetentionAsync(CancellationToken ct)
	{
		var beforeCount = await _db.CriticalErrorLogs.CountAsync(ct);
		await _criticalErrorLogService.ApplyRetentionPolicyAsync(ct);
		var afterCount = await _db.CriticalErrorLogs.CountAsync(ct);
		var removedCount = Math.Max(beforeCount - afterCount, 0);

		return new DatabaseMaintenanceResult
		{
			AffectedRows = removedCount,
			Message = removedCount == 0
				? "Critical error logs already match the configured retention policy."
				: $"Removed {removedCount} critical error log entr{(removedCount == 1 ? "y" : "ies")}."
		};
	}

	private const int JobDeleteBatchSize = 50;

	/// <summary>
	/// Jobs that ended, whatever the outcome, before the cutoff. Paused and Stalled jobs can still be
	/// resumed, so they are never old history.
	/// </summary>
	private IQueryable<Job> FinishedJobsOlderThan(DateTime cutoff)
		=> _db.Jobs.Where(job =>
			(job.Status == JobStatus.Completed || job.Status == JobStatus.Failed || job.Status == JobStatus.Cancelled)
			&& (job.CompletedAt ?? job.CreatedAt) < cutoff);

	private async Task<DatabaseMaintenanceResult> DeleteFinishedJobsOlderThanRetentionAsync(CancellationToken ct)
	{
		var retentionCutoff = DateTime.UtcNow.AddDays(-DatabaseMaintenanceDefaults.HistoryRetentionDays);

		// Ids only: a job row carries megabytes of output, and loading every old one would not fit in memory.
		// The database's own foreign keys remove each job's messages, statistics, steps and change sets.
		var candidates = await FinishedJobsOlderThan(retentionCutoff)
			.Select(job => new { job.Id, job.ProjectId })
			.ToListAsync(ct);

		if (candidates.Count == 0)
		{
			return new DatabaseMaintenanceResult
			{
				Message = $"No finished jobs older than {DatabaseMaintenanceDefaults.HistoryRetentionDays} days were found."
			};
		}

		var deleted = new List<(Guid JobId, Guid ProjectId)>(candidates.Count);
		foreach (var batch in candidates.Chunk(JobDeleteBatchSize))
		{
			var ids = batch.Select(job => job.Id).ToList();

			// The status is checked again by the delete itself: a follow-up can put a finished job back to work.
			await FinishedJobsOlderThan(retentionCutoff)
				.Where(job => ids.Contains(job.Id))
				.ExecuteDeleteAsync(ct);

			var remaining = await _db.Jobs
				.Where(job => ids.Contains(job.Id))
				.Select(job => job.Id)
				.ToListAsync(ct);
			deleted.AddRange(batch
				.Where(job => !remaining.Contains(job.Id))
				.Select(job => (job.Id, job.ProjectId)));
		}

		await AttachmentFiles.DeleteJobFilesAsync(_db, deleted);

		return new DatabaseMaintenanceResult
		{
			AffectedRows = deleted.Count,
			Message = deleted.Count == 0
				? $"No finished jobs older than {DatabaseMaintenanceDefaults.HistoryRetentionDays} days were found."
				: $"Deleted {deleted.Count} finished job{(deleted.Count == 1 ? string.Empty : "s")} older than {DatabaseMaintenanceDefaults.HistoryRetentionDays} days. Compact the database to return the space to the disk."
		};
	}

	private async Task<DatabaseMaintenanceResult> DeleteProviderUsageOlderThanRetentionAsync(CancellationToken ct)
	{
		var retentionCutoff = DateTime.UtcNow.AddDays(-DatabaseMaintenanceDefaults.HistoryRetentionDays);
		var records = await _db.ProviderUsageRecords
			.Where(record => record.RecordedAt < retentionCutoff)
			.ToListAsync(ct);

		if (records.Count == 0)
		{
			return new DatabaseMaintenanceResult
			{
				Message = $"No provider usage records older than {DatabaseMaintenanceDefaults.HistoryRetentionDays} days were found."
			};
		}

		_db.ProviderUsageRecords.RemoveRange(records);
		await _db.SaveChangesAsync(ct);

		return new DatabaseMaintenanceResult
		{
			AffectedRows = records.Count,
			Message = $"Deleted {records.Count} provider usage record{(records.Count == 1 ? string.Empty : "s")} older than {DatabaseMaintenanceDefaults.HistoryRetentionDays} days."
		};
	}

	private async Task<DatabaseMaintenanceResult> CompactDatabaseAsync(string provider, CancellationToken ct)
	{
		if (string.Equals(provider, "mysql", StringComparison.OrdinalIgnoreCase))
		{
			return await CompactMySqlDatabaseAsync(ct);
		}

		if (!string.Equals(provider, "sqlite", StringComparison.OrdinalIgnoreCase))
		{
			throw new InvalidOperationException("Database compaction is supported only for SQLite and MySQL databases.");
		}

		await ExecuteNonQueryAsync("PRAGMA wal_checkpoint(TRUNCATE);", ct);
		await ExecuteNonQueryAsync("VACUUM;", ct);

		return new DatabaseMaintenanceResult
		{
			Message = "Compacted the SQLite database file and truncated the WAL where possible."
		};
	}

	/// <summary>
	/// InnoDB keeps the space of deleted rows inside each table's file. OPTIMIZE TABLE rebuilds the table,
	/// which hands that space back to the disk and refreshes the sizes the storage summary reads.
	/// </summary>
	private async Task<DatabaseMaintenanceResult> CompactMySqlDatabaseAsync(CancellationToken ct)
	{
		var tables = await ExecuteStringListAsync(
			"SELECT table_name FROM information_schema.tables WHERE table_schema = DATABASE() AND table_type = 'BASE TABLE' ORDER BY table_name",
			ct);

		foreach (var table in tables)
		{
			await ExecuteNonQueryAsync($"OPTIMIZE TABLE `{table.Replace("`", "``", StringComparison.Ordinal)}`;", ct, MySqlRebuildTimeout);
		}

		return new DatabaseMaintenanceResult
		{
			AffectedRows = tables.Count,
			Message = $"Rebuilt {tables.Count} table{(tables.Count == 1 ? string.Empty : "s")} and returned their unused space to the disk."
		};
	}

	private string GetProvider()
	{
		var providerName = _db.Database.ProviderName ?? string.Empty;

		if (providerName.Contains("Sqlite", StringComparison.OrdinalIgnoreCase))
		{
			return "sqlite";
		}

		if (providerName.Contains("MySql", StringComparison.OrdinalIgnoreCase) ||
			providerName.Contains("MariaDb", StringComparison.OrdinalIgnoreCase))
		{
			return "mysql";
		}

		return string.IsNullOrWhiteSpace(providerName) ? "unknown" : providerName;
	}

	private string? GetDatabaseLocation(string provider)
	{
		if (!string.Equals(provider, "sqlite", StringComparison.OrdinalIgnoreCase))
		{
			return null;
		}

		return GetSqliteDatabasePath() ?? "In-memory SQLite";
	}

	private async Task<DatabaseSizeDetails> GetCurrentSizeDetailsAsync(string provider, CancellationToken ct)
	{
		if (string.Equals(provider, "sqlite", StringComparison.OrdinalIgnoreCase))
		{
			return await GetSqliteSizeDetailsAsync(ct);
		}

		var sizeBytes = provider switch
		{
			"mysql" => await ExecuteScalarInt64Async(
				"SELECT COALESCE(SUM(data_length + index_length), 0) FROM information_schema.tables WHERE table_schema = DATABASE()",
				ct),
			_ => null
		};

		return new DatabaseSizeDetails
		{
			TotalSizeBytes = sizeBytes
		};
	}

	private async Task<DatabaseSizeDetails> GetSqliteSizeDetailsAsync(CancellationToken ct)
	{
		var dataSourcePath = GetSqliteDatabasePath();
		if (!string.IsNullOrWhiteSpace(dataSourcePath))
		{
			var dataFile = new FileInfo(dataSourcePath);
			var walFile = new FileInfo($"{dataSourcePath}-wal");
			var sharedMemoryFile = new FileInfo($"{dataSourcePath}-shm");
			var dataFileBytes = dataFile.Exists ? dataFile.Length : 0;
			var walFileBytes = walFile.Exists ? walFile.Length : 0;
			var sharedMemoryFileBytes = sharedMemoryFile.Exists ? sharedMemoryFile.Length : 0;

			return new DatabaseSizeDetails
			{
				DataFileSizeBytes = dataFileBytes,
				WalFileSizeBytes = walFile.Exists ? walFileBytes : null,
				SharedMemoryFileSizeBytes = sharedMemoryFile.Exists ? sharedMemoryFileBytes : null,
				TotalSizeBytes = dataFileBytes + walFileBytes + sharedMemoryFileBytes
			};
		}

		var pageSize = await ExecuteScalarInt64Async("PRAGMA page_size;", ct) ?? 0;
		var pageCount = await ExecuteScalarInt64Async("PRAGMA page_count;", ct) ?? 0;
		return new DatabaseSizeDetails
		{
			TotalSizeBytes = pageSize * pageCount
		};
	}

	private string? GetSqliteDatabasePath()
	{
		var connectionString = _db.Database.GetConnectionString();
		if (string.IsNullOrWhiteSpace(connectionString))
		{
			return null;
		}

		var builder = new SqliteConnectionStringBuilder(connectionString);
		if (string.IsNullOrWhiteSpace(builder.DataSource) ||
			string.Equals(builder.DataSource, ":memory:", StringComparison.OrdinalIgnoreCase) ||
			builder.Mode == SqliteOpenMode.Memory)
		{
			return null;
		}

		return Path.GetFullPath(builder.DataSource);
	}

	private async Task<long?> ExecuteScalarInt64Async(string sql, CancellationToken ct)
	{
		var result = await ExecuteScalarAsync(sql, ct);
		if (result == null || result is DBNull)
		{
			return null;
		}

		return Convert.ToInt64(result, CultureInfo.InvariantCulture);
	}

	private async Task<object?> ExecuteScalarAsync(string sql, CancellationToken ct)
	{
		var connection = _db.Database.GetDbConnection();
		var shouldClose = connection.State != ConnectionState.Open;

		if (shouldClose)
		{
			await connection.OpenAsync(ct);
		}

		try
		{
			await using var command = connection.CreateCommand();
			command.CommandText = sql;
			return await command.ExecuteScalarAsync(ct);
		}
		finally
		{
			if (shouldClose)
			{
				await connection.CloseAsync();
			}
		}
	}

	/// <summary>Rebuilding a table full of job output takes far longer than the default command timeout allows.</summary>
	private static readonly TimeSpan MySqlRebuildTimeout = TimeSpan.FromMinutes(15);

	private async Task<List<string>> ExecuteStringListAsync(string sql, CancellationToken ct)
	{
		var connection = _db.Database.GetDbConnection();
		var shouldClose = connection.State != ConnectionState.Open;

		if (shouldClose)
		{
			await connection.OpenAsync(ct);
		}

		try
		{
			await using var command = connection.CreateCommand();
			command.CommandText = sql;
			await using var reader = await command.ExecuteReaderAsync(ct);

			var values = new List<string>();
			while (await reader.ReadAsync(ct))
			{
				values.Add(reader.GetString(0));
			}

			return values;
		}
		finally
		{
			if (shouldClose)
			{
				await connection.CloseAsync();
			}
		}
	}

	private async Task ExecuteNonQueryAsync(string sql, CancellationToken ct, TimeSpan? timeout = null)
	{
		var connection = _db.Database.GetDbConnection();
		var shouldClose = connection.State != ConnectionState.Open;

		if (shouldClose)
		{
			await connection.OpenAsync(ct);
		}

		try
		{
			await using var command = connection.CreateCommand();
			command.CommandText = sql;
			if (timeout is { } commandTimeout)
			{
				command.CommandTimeout = (int)commandTimeout.TotalSeconds;
			}

			await command.ExecuteNonQueryAsync(ct);
		}
		finally
		{
			if (shouldClose)
			{
				await connection.CloseAsync();
			}
		}
	}

	private sealed class DatabaseSizeDetails
	{
		public long? TotalSizeBytes { get; set; }
		public long? DataFileSizeBytes { get; set; }
		public long? WalFileSizeBytes { get; set; }
		public long? SharedMemoryFileSizeBytes { get; set; }
	}

	private static string GetProviderDisplayName(string provider)
	{
		return provider switch
		{
			"sqlite" => "SQLite",
			"mysql" => "MySQL",
			_ => provider
		};
	}

	private static bool HasEnvironmentOverride()
	{
		return !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DATABASE_PROVIDER")) ||
			!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ConnectionStrings__Default")) ||
			!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CONNECTIONSTRINGS__DEFAULT"));
	}

	private static DatabaseRuntimeConfiguration? GetPendingConfiguration(
		DatabaseRuntimeConfiguration? runtimeConfiguration,
		string currentProvider,
		string? currentConnectionString)
	{
		if (runtimeConfiguration == null ||
			string.IsNullOrWhiteSpace(runtimeConfiguration.Provider) ||
			string.IsNullOrWhiteSpace(runtimeConfiguration.ConnectionString))
		{
			return null;
		}

		var pendingProvider = DataServiceExtensions.ResolveProviderName(runtimeConfiguration.Provider);
		return MatchesCurrentDatabase(
			pendingProvider,
			runtimeConfiguration.ConnectionString,
			currentProvider,
			currentConnectionString)
			? null
			: runtimeConfiguration;
	}

	private static string BuildConnectionStringPreview(string provider, string? connectionString)
	{
		if (string.IsNullOrWhiteSpace(connectionString))
		{
			return "Not configured";
		}

		if (string.Equals(provider, "sqlite", StringComparison.OrdinalIgnoreCase))
		{
			try
			{
				var builder = new SqliteConnectionStringBuilder(connectionString);
				if (string.IsNullOrWhiteSpace(builder.DataSource))
				{
					return "SQLite";
				}

				return string.Equals(builder.DataSource, ":memory:", StringComparison.OrdinalIgnoreCase)
					? "In-memory SQLite"
					: Path.GetFullPath(builder.DataSource);
			}
			catch
			{
				return "SQLite";
			}
		}

		try
		{
			var builder = new System.Data.Common.DbConnectionStringBuilder
			{
				ConnectionString = connectionString
			};

			foreach (var key in builder.Keys.OfType<string>().ToList())
			{
				if (IsSecretConnectionStringKey(key))
				{
					builder[key] = "********";
				}
			}

			return builder.ConnectionString;
		}
		catch
		{
			return "Configured";
		}
	}

	private static bool IsSecretConnectionStringKey(string key)
	{
		return key.Equals("Password", StringComparison.OrdinalIgnoreCase) ||
			key.Equals("Pwd", StringComparison.OrdinalIgnoreCase) ||
			key.Equals("User ID", StringComparison.OrdinalIgnoreCase) ||
			key.Equals("Uid", StringComparison.OrdinalIgnoreCase) ||
			key.Equals("Username", StringComparison.OrdinalIgnoreCase);
	}

	private static string NormalizeTargetConnectionString(string provider, string? connectionString)
	{
		var trimmedConnectionString = connectionString?.Trim();
		if (string.IsNullOrWhiteSpace(trimmedConnectionString))
		{
			throw new InvalidOperationException("Enter a target connection string before starting a migration.");
		}

		if (!string.Equals(provider, "sqlite", StringComparison.OrdinalIgnoreCase))
		{
			return trimmedConnectionString;
		}

		var builder = new SqliteConnectionStringBuilder(trimmedConnectionString);
		if (string.IsNullOrWhiteSpace(builder.DataSource) ||
			string.Equals(builder.DataSource, ":memory:", StringComparison.OrdinalIgnoreCase) ||
			builder.Mode == SqliteOpenMode.Memory)
		{
			throw new InvalidOperationException("Choose a file-based SQLite connection string for the migration target.");
		}

		builder.DataSource = Path.GetFullPath(builder.DataSource);
		var directory = Path.GetDirectoryName(builder.DataSource);
		if (!string.IsNullOrWhiteSpace(directory))
		{
			Directory.CreateDirectory(directory);
		}

		return builder.ToString();
	}

	private static bool MatchesCurrentDatabase(
		string targetProvider,
		string? targetConnectionString,
		string currentProvider,
		string? currentConnectionString)
	{
		if (!string.Equals(targetProvider, currentProvider, StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}

		return string.Equals(
			NormalizeConnectionStringForComparison(targetProvider, targetConnectionString),
			NormalizeConnectionStringForComparison(currentProvider, currentConnectionString),
			StringComparison.OrdinalIgnoreCase);
	}

	private static string NormalizeConnectionStringForComparison(string provider, string? connectionString)
	{
		if (string.IsNullOrWhiteSpace(connectionString))
		{
			return string.Empty;
		}

		if (!string.Equals(provider, "sqlite", StringComparison.OrdinalIgnoreCase))
		{
			return connectionString.Trim();
		}

		try
		{
			var builder = new SqliteConnectionStringBuilder(connectionString);
			if (!string.IsNullOrWhiteSpace(builder.DataSource) &&
				!string.Equals(builder.DataSource, ":memory:", StringComparison.OrdinalIgnoreCase) &&
				builder.Mode != SqliteOpenMode.Memory)
			{
				builder.DataSource = Path.GetFullPath(builder.DataSource);
			}

			return builder.ToString();
		}
		catch
		{
			return connectionString.Trim();
		}
	}

	private static IEnumerable<IEntityType> GetOrderedEntityTypes(VibeSwarmDbContext dbContext)
	{
		var entityTypes = dbContext.Model.GetEntityTypes()
			.Where(entityType =>
				!entityType.IsOwned() &&
				entityType.FindPrimaryKey() != null &&
				entityType.ClrType.IsClass &&
				entityType.GetTableName() != null)
			.OrderBy(entityType => entityType.Name, StringComparer.Ordinal)
			.ToList();
		var entityTypeSet = entityTypes.ToHashSet();
		var remaining = new HashSet<IEntityType>(entityTypes);
		var ordered = new List<IEntityType>(entityTypes.Count);

		while (remaining.Count > 0)
		{
			var ready = remaining
				.Where(entityType => entityType
					.GetForeignKeys()
					.Where(foreignKey => !foreignKey.IsOwnership && foreignKey.PrincipalEntityType != entityType)
					.Select(foreignKey => foreignKey.PrincipalEntityType)
					.Where(entityTypeSet.Contains)
					.All(principal => !remaining.Contains(principal)))
				.OrderBy(entityType => entityType.Name, StringComparer.Ordinal)
				.ToList();

			if (ready.Count == 0)
			{
				ready = remaining
					.OrderBy(entityType => entityType.Name, StringComparer.Ordinal)
					.ToList();
			}

			foreach (var entityType in ready)
			{
				ordered.Add(entityType);
				remaining.Remove(entityType);
			}
		}

		return ordered;
	}

	private static async Task<(int TableCount, int RowCount)> CopyAllDataAsync(
		VibeSwarmDbContext sourceDb,
		VibeSwarmDbContext targetDb,
		CancellationToken ct)
	{
		var entityTypes = GetOrderedEntityTypes(sourceDb);
		var copiedTableCount = 0;
		var copiedRowCount = 0;

		await using var transaction = await targetDb.Database.BeginTransactionAsync(ct);
		targetDb.ChangeTracker.AutoDetectChangesEnabled = false;

		try
		{
			foreach (var entityType in entityTypes)
			{
				var clones = await CloneEntitiesAsync(sourceDb, entityType, ct);
				if (clones.Count == 0)
				{
					continue;
				}

				await AddEntitiesAsync(targetDb, entityType.ClrType, clones, ct);
				copiedTableCount++;
				copiedRowCount += clones.Count;
			}

			await transaction.CommitAsync(ct);
			return (copiedTableCount, copiedRowCount);
		}
		catch
		{
			await transaction.RollbackAsync(ct);
			throw;
		}
		finally
		{
			targetDb.ChangeTracker.AutoDetectChangesEnabled = true;
		}
	}

	private static async Task<bool> HasExistingApplicationDataAsync(VibeSwarmDbContext dbContext, CancellationToken ct)
	{
		foreach (var entityType in GetOrderedEntityTypes(dbContext))
		{
			if (await HasAnyEntitiesAsync(dbContext, entityType.ClrType, ct))
			{
				return true;
			}
		}

		return false;
	}

	private static async Task<List<object>> CloneEntitiesAsync(
		VibeSwarmDbContext dbContext,
		IEntityType entityType,
		CancellationToken ct)
	{
		var sourceEntities = await LoadEntitiesAsync(dbContext, entityType.ClrType, ct);
		var clones = new List<object>(sourceEntities.Count);

		foreach (var sourceEntity in sourceEntities)
		{
			var clone = Activator.CreateInstance(entityType.ClrType)
				?? throw new InvalidOperationException($"Could not create an instance of {entityType.ClrType.Name}.");

			foreach (var property in entityType.GetProperties())
			{
				if (property.IsShadowProperty() || ShouldSkipPropertyCopy(property))
				{
					continue;
				}

				var propertyInfo = property.PropertyInfo;
				if (propertyInfo == null || !propertyInfo.CanRead || !propertyInfo.CanWrite)
				{
					continue;
				}

				propertyInfo.SetValue(clone, propertyInfo.GetValue(sourceEntity));
			}

			clones.Add(clone);
		}

		return clones;
	}

	private static bool ShouldSkipPropertyCopy(IProperty property)
	{
		if (property.IsConcurrencyToken && property.ValueGenerated == ValueGenerated.OnAddOrUpdate)
		{
			return true;
		}

		if (!property.IsPrimaryKey())
		{
			return false;
		}

		return property.ValueGenerated != ValueGenerated.Never &&
			(property.ClrType == typeof(int) ||
				property.ClrType == typeof(long) ||
				property.ClrType == typeof(int?) ||
				property.ClrType == typeof(long?));
	}

	private static Task<IReadOnlyList<object>> LoadEntitiesAsync(
		VibeSwarmDbContext dbContext,
		Type clrType,
		CancellationToken ct)
	{
		return (Task<IReadOnlyList<object>>)LoadEntitiesMethod
			.MakeGenericMethod(clrType)
			.Invoke(null, [dbContext, ct])!;
	}

	private static async Task<IReadOnlyList<object>> LoadEntitiesAsyncCore<TEntity>(
		VibeSwarmDbContext dbContext,
		CancellationToken ct)
		where TEntity : class
	{
		var entities = await dbContext.Set<TEntity>()
			.AsNoTracking()
			.ToListAsync(ct);
		return entities.Cast<object>().ToList();
	}

	private static Task AddEntitiesAsync(
		VibeSwarmDbContext dbContext,
		Type clrType,
		IReadOnlyList<object> entities,
		CancellationToken ct)
	{
		return (Task)AddEntitiesMethod
			.MakeGenericMethod(clrType)
			.Invoke(null, [dbContext, entities, ct])!;
	}

	private static async Task AddEntitiesAsyncCore<TEntity>(
		VibeSwarmDbContext dbContext,
		IReadOnlyList<object> entities,
		CancellationToken ct)
		where TEntity : class
	{
		dbContext.Set<TEntity>().AddRange(entities.Cast<TEntity>());
		await dbContext.SaveChangesAsync(ct);
	}

	private static Task<bool> HasAnyEntitiesAsync(
		VibeSwarmDbContext dbContext,
		Type clrType,
		CancellationToken ct)
	{
		return (Task<bool>)HasAnyEntitiesMethod
			.MakeGenericMethod(clrType)
			.Invoke(null, [dbContext, ct])!;
	}

	private static Task<bool> HasAnyEntitiesAsyncCore<TEntity>(
		VibeSwarmDbContext dbContext,
		CancellationToken ct)
		where TEntity : class
	{
		return dbContext.Set<TEntity>().AnyAsync(ct);
	}
}
