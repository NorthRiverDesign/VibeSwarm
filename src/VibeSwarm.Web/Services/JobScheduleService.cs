using Microsoft.EntityFrameworkCore;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Utilities;
using VibeSwarm.Shared.Validation;

namespace VibeSwarm.Shared.Services;

public class JobScheduleService : IJobScheduleService
{
	private readonly VibeSwarmDbContext _dbContext;

	public JobScheduleService(VibeSwarmDbContext dbContext)
	{
		_dbContext = dbContext;
	}

	public async Task<IEnumerable<JobSchedule>> GetAllAsync(CancellationToken cancellationToken = default)
	{
		var schedules = await BuildQuery()
			.OrderBy(schedule => schedule.IsEnabled ? 0 : 1)
			.ThenBy(schedule => schedule.NextRunAtUtc)
			.ThenBy(schedule => schedule.CreatedAt)
			.ToListAsync(cancellationToken);
		await NameProfilesAsync(schedules, cancellationToken);
		await FindLastJobsAsync(schedules, cancellationToken);
		return schedules;
	}

	public async Task<JobSchedule?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
	{
		var schedule = await BuildQuery()
			.FirstOrDefaultAsync(schedule => schedule.Id == id, cancellationToken);
		if (schedule != null)
		{
			await NameProfilesAsync([schedule], cancellationToken);
			await FindLastJobsAsync([schedule], cancellationToken);
		}

		return schedule;
	}

	/// <summary>Fills each schedule's profile name, which the list shows instead of a provider and model.</summary>
	private async Task NameProfilesAsync(IReadOnlyCollection<JobSchedule> schedules, CancellationToken cancellationToken)
	{
		var profileIds = schedules.Where(schedule => schedule.ProfileId.HasValue).Select(schedule => schedule.ProfileId!.Value).Distinct().ToList();
		if (profileIds.Count == 0)
		{
			return;
		}

		var names = await _dbContext.Profiles
			.AsNoTracking()
			.Where(profile => profileIds.Contains(profile.Id))
			.ToDictionaryAsync(profile => profile.Id, profile => profile.Name, cancellationToken);
		foreach (var schedule in schedules)
		{
			schedule.ProfileName = schedule.ProfileId is Guid id ? names.GetValueOrDefault(id) : null;
		}
	}

	/// <summary>
	/// Fills each schedule's newest job, which the list links to as its last run. Only the job's
	/// id and status are read: a schedule every few minutes keeps thousands of jobs.
	/// </summary>
	private async Task FindLastJobsAsync(IReadOnlyCollection<JobSchedule> schedules, CancellationToken cancellationToken)
	{
		var scheduleIds = schedules
			.Where(schedule => schedule.ScheduleType == JobScheduleType.RunJob)
			.Select(schedule => schedule.Id)
			.ToList();
		if (scheduleIds.Count == 0)
		{
			return;
		}

		var lastJobIds = await _dbContext.JobSchedules
			.AsNoTracking()
			.Where(schedule => scheduleIds.Contains(schedule.Id))
			.Select(schedule => new
			{
				schedule.Id,
				LastJobId = _dbContext.Jobs
					.Where(job => job.JobScheduleId == schedule.Id)
					.OrderByDescending(job => job.ScheduledForUtc)
					.ThenByDescending(job => job.CreatedAt)
					.Select(job => (Guid?)job.Id)
					.FirstOrDefault()
			})
			.ToDictionaryAsync(row => row.Id, row => row.LastJobId, cancellationToken);

		var jobIds = lastJobIds.Values.OfType<Guid>().ToList();
		var statuses = jobIds.Count == 0
			? []
			: await _dbContext.Jobs
				.AsNoTracking()
				.Where(job => jobIds.Contains(job.Id))
				.Select(job => new { job.Id, job.Status })
				.ToDictionaryAsync(job => job.Id, job => job.Status, cancellationToken);

		foreach (var schedule in schedules)
		{
			schedule.LastJobId = lastJobIds.GetValueOrDefault(schedule.Id);
			schedule.LastJobStatus = schedule.LastJobId is Guid jobId && statuses.TryGetValue(jobId, out var status) ? status : null;
		}
	}

	/// <summary>
	/// Fills the schedule's provider and model from its profile, whatever the client sent, and
	/// gives a schedule sent with a provider but no profile the profile that runs the same thing.
	/// </summary>
	private async Task ApplyProfileAsync(JobSchedule schedule, CancellationToken cancellationToken)
	{
		if (schedule.ProfileId is Guid profileId)
		{
			var profiles = await _dbContext.Profiles
				.AsNoTracking()
				.Where(profile => profile.Id == profileId)
				.ToDictionaryAsync(profile => profile.Id, cancellationToken);
			VibeSwarm.Web.Services.ProfileLinks.ApplyScheduleLink(schedule, profiles);
		}

		await VibeSwarm.Web.Services.ProfileService.LinkScheduleAsync(_dbContext, schedule, cancellationToken);
	}

	public async Task<JobSchedule> CreateAsync(JobSchedule schedule, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(schedule);

		NormalizeSchedule(schedule);
		await ApplyProfileAsync(schedule, cancellationToken);
		ValidationHelper.ValidateObject(schedule);
		await ValidateReferencesAsync(schedule, cancellationToken);
		var schedulerTimeZone = await GetSchedulerTimeZoneAsync(cancellationToken);

		schedule.Id = Guid.NewGuid();
		schedule.CreatedAt = DateTime.UtcNow;
		schedule.UpdatedAt = null;
		schedule.NextRunAtUtc = JobScheduleCalculator.CalculateNextRunUtc(schedule, DateTime.UtcNow, schedulerTimeZone);
		schedule.LastError = null;

		_dbContext.JobSchedules.Add(schedule);
		await _dbContext.SaveChangesAsync(cancellationToken);

		return await GetByIdAsync(schedule.Id, cancellationToken) ?? schedule;
	}

	public async Task<JobSchedule> UpdateAsync(JobSchedule schedule, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(schedule);

		var existing = await _dbContext.JobSchedules
			.FirstOrDefaultAsync(item => item.Id == schedule.Id, cancellationToken);
		if (existing == null)
		{
			throw new InvalidOperationException($"Schedule with ID {schedule.Id} not found.");
		}

		existing.ProjectId = schedule.ProjectId;
		existing.ScheduleType = schedule.ScheduleType;
		existing.ProviderId = schedule.ProviderId;
		existing.ProfileId = schedule.ProfileId;
		existing.InferenceProviderId = schedule.InferenceProviderId;
		existing.Prompt = schedule.Prompt;
		existing.ModelId = schedule.ModelId;
		existing.IdeaCount = schedule.IdeaCount;
		existing.Frequency = schedule.Frequency;
		existing.HourUtc = schedule.HourUtc;
		existing.MinuteUtc = schedule.MinuteUtc;
		existing.WeeklyDay = schedule.WeeklyDay;
		existing.DayOfMonth = schedule.DayOfMonth;
		existing.IsEnabled = schedule.IsEnabled;
		existing.UpdatedAt = DateTime.UtcNow;

		NormalizeSchedule(existing);
		await ApplyProfileAsync(existing, cancellationToken);
		ValidationHelper.ValidateObject(existing);
		await ValidateReferencesAsync(existing, cancellationToken);
		var schedulerTimeZone = await GetSchedulerTimeZoneAsync(cancellationToken);

		existing.NextRunAtUtc = JobScheduleCalculator.CalculateNextRunUtc(existing, DateTime.UtcNow, schedulerTimeZone);
		if (existing.IsEnabled)
		{
			existing.LastError = null;
		}

		await _dbContext.SaveChangesAsync(cancellationToken);

		return await GetByIdAsync(existing.Id, cancellationToken) ?? existing;
	}

	public async Task<JobSchedule> SetEnabledAsync(Guid id, bool isEnabled, CancellationToken cancellationToken = default)
	{
		var schedule = await _dbContext.JobSchedules.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
		if (schedule == null)
		{
			throw new InvalidOperationException($"Schedule with ID {id} not found.");
		}

		schedule.IsEnabled = isEnabled;
		schedule.UpdatedAt = DateTime.UtcNow;
		var schedulerTimeZone = await GetSchedulerTimeZoneAsync(cancellationToken);
		schedule.NextRunAtUtc = JobScheduleCalculator.CalculateNextRunUtc(schedule, DateTime.UtcNow, schedulerTimeZone);
		if (isEnabled)
		{
			schedule.LastError = null;
		}

		await _dbContext.SaveChangesAsync(cancellationToken);

		return await GetByIdAsync(schedule.Id, cancellationToken) ?? schedule;
	}

	public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
	{
		var schedule = await _dbContext.JobSchedules.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
		if (schedule == null)
		{
			return;
		}

		_dbContext.JobSchedules.Remove(schedule);
		await _dbContext.SaveChangesAsync(cancellationToken);
	}

	private IQueryable<JobSchedule> BuildQuery()
	{
		return _dbContext.JobSchedules
			.Include(schedule => schedule.Project)
			.Include(schedule => schedule.Provider)
			.Include(schedule => schedule.InferenceProvider);
	}

	private async Task ValidateReferencesAsync(JobSchedule schedule, CancellationToken cancellationToken)
	{
		var projectExists = await _dbContext.Projects.AnyAsync(project => project.Id == schedule.ProjectId, cancellationToken);
		if (!projectExists)
		{
			throw new InvalidOperationException("The selected project was not found.");
		}

		if (schedule.ScheduleType == JobScheduleType.GenerateIdeas)
		{
			if (!schedule.InferenceProviderId.HasValue || schedule.InferenceProviderId == Guid.Empty)
			{
				throw new InvalidOperationException("The selected inference provider is not enabled.");
			}

			var inferenceProviderExists = await _dbContext.InferenceProviders
				.AnyAsync(provider => provider.Id == schedule.InferenceProviderId.Value && provider.IsEnabled, cancellationToken);
			if (!inferenceProviderExists)
			{
				throw new InvalidOperationException("The selected inference provider is not enabled.");
			}

			if (string.IsNullOrWhiteSpace(schedule.ModelId))
			{
				return;
			}

			var inferenceModelExists = await _dbContext.InferenceModels
				.AnyAsync(model =>
					model.InferenceProviderId == schedule.InferenceProviderId.Value &&
					model.IsAvailable &&
					model.ModelId == schedule.ModelId,
					cancellationToken);
			if (!inferenceModelExists)
			{
				throw new InvalidOperationException("The selected model is not available for the chosen inference provider.");
			}

			return;
		}

		// Naming neither a profile nor a provider runs the job on the project's Build profile.
		if (schedule.ProviderId is Guid scheduledProviderId
			&& !await _dbContext.Providers.AnyAsync(provider => provider.Id == scheduledProviderId && provider.IsEnabled, cancellationToken))
		{
			throw new InvalidOperationException(schedule.ProfileId.HasValue
				? "The selected profile's provider is not enabled."
				: "The selected provider is not enabled.");
		}

		if (!schedule.ProviderId.HasValue)
		{
			return;
		}

		if (string.IsNullOrWhiteSpace(schedule.ModelId))
		{
			return;
		}

		var providerId = schedule.ProviderId;
		if (!providerId.HasValue || providerId == Guid.Empty)
		{
			throw new InvalidOperationException("The selected provider is not enabled.");
		}

		var modelExists = await _dbContext.ProviderModels
			.AnyAsync(model =>
				model.ProviderId == providerId.Value &&
				model.IsAvailable &&
				model.ModelId == schedule.ModelId,
				cancellationToken);
		if (!modelExists)
		{
			throw new InvalidOperationException("The selected model is not available for the chosen provider.");
		}
	}

	private static void NormalizeSchedule(JobSchedule schedule)
	{
		schedule.Prompt = schedule.Prompt?.Trim() ?? string.Empty;
		schedule.ModelId = string.IsNullOrWhiteSpace(schedule.ModelId) ? null : schedule.ModelId.Trim();
		schedule.LastError = string.IsNullOrWhiteSpace(schedule.LastError) ? null : schedule.LastError.Trim();
		schedule.ProviderId = schedule.ProviderId == Guid.Empty ? null : schedule.ProviderId;
		schedule.InferenceProviderId = schedule.InferenceProviderId == Guid.Empty ? null : schedule.InferenceProviderId;
		schedule.IdeaCount = Math.Clamp(schedule.IdeaCount, ValidationLimits.JobScheduleIdeaCountMin, ValidationLimits.JobScheduleIdeaCountMax);
		if (schedule.ScheduleType == JobScheduleType.GenerateIdeas)
		{
			schedule.ProviderId = null;
			schedule.Prompt = string.Empty;
			return;
		}

		schedule.InferenceProviderId = null;
		// A model belongs to a provider; with neither a profile nor a provider there is none.
		if (!schedule.ProfileId.HasValue && !schedule.ProviderId.HasValue)
		{
			schedule.ModelId = null;
		}
	}

	private async Task<TimeZoneInfo> GetSchedulerTimeZoneAsync(CancellationToken cancellationToken)
	{
		var timeZoneId = await _dbContext.AppSettings
			.OrderBy(settings => settings.Id)
			.Select(settings => settings.TimeZoneId)
			.FirstOrDefaultAsync(cancellationToken);

		return DateTimeHelper.ResolveTimeZone(timeZoneId);
	}
}
