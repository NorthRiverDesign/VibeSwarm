using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.Utilities;
using VibeSwarm.Web.Services;

namespace VibeSwarm.Tests;

public sealed class JobScheduleServiceTests : IDisposable
{
	private readonly SqliteConnection _connection;
	private readonly DbContextOptions<VibeSwarmDbContext> _dbOptions;

	public JobScheduleServiceTests()
	{
		_connection = new SqliteConnection("Data Source=:memory:");
		_connection.Open();

		_dbOptions = new DbContextOptionsBuilder<VibeSwarmDbContext>()
			.UseSqlite(_connection)
			.Options;

		using var dbContext = CreateDbContext();
		dbContext.Database.EnsureCreated();
	}

	[Fact]
	public async Task CreateAsync_TakesAProfileOrNothing_AndAnIdeaScheduleTakesAnInferenceProfile()
	{
		await using var dbContext = CreateDbContext();
		var project = CreateProject();
		var provider = CreateProvider();
		var grok = new InferenceProvider { Id = Guid.NewGuid(), Name = "Grok", ProviderType = VibeSwarm.Shared.Inference.InferenceProviderType.Grok, Endpoint = "https://api.x.ai", IsEnabled = true };
		var nightly = new Profile { Id = Guid.NewGuid(), Name = "Nightly", ProviderId = provider.Id, ModelId = "night-model" };
		var ideas = new Profile { Id = Guid.NewGuid(), Name = "Grok ideas", InferenceProviderId = grok.Id, ModelId = "grok-4" };
		dbContext.Projects.Add(project);
		dbContext.Providers.Add(provider);
		dbContext.InferenceProviders.Add(grok);
		dbContext.ProviderModels.Add(new ProviderModel { Id = Guid.NewGuid(), ProviderId = provider.Id, ModelId = "night-model", IsAvailable = true });
		dbContext.InferenceModels.Add(new InferenceModel { InferenceProviderId = grok.Id, ModelId = "grok-4", IsAvailable = true });
		dbContext.Profiles.AddRange(nightly, ideas);
		await dbContext.SaveChangesAsync();
		var service = new JobScheduleService(dbContext);

		// Each is checked the way the API checks it on arrival, before the service fills anything in:
		// the editor sends a profile and never a provider.
		static bool ArrivesValid(JobSchedule schedule)
			=> System.ComponentModel.DataAnnotations.Validator.TryValidateObject(schedule, new System.ComponentModel.DataAnnotations.ValidationContext(schedule), null, validateAllProperties: true);
		JobSchedule Daily(JobScheduleType type, Guid? profileId) => new()
		{
			ProjectId = project.Id,
			ScheduleType = type,
			ProfileId = profileId,
			Prompt = type == JobScheduleType.RunJob ? "update dependencies" : string.Empty,
			Frequency = JobScheduleFrequency.Daily,
			HourUtc = 9
		};

		var onAProfile = Daily(JobScheduleType.RunJob, nightly.Id);
		Assert.True(ArrivesValid(onAProfile));
		var saved = await service.CreateAsync(onAProfile);
		Assert.Equal(((Guid?)nightly.Id, "Nightly", (Guid?)provider.Id, "night-model"), (saved.ProfileId, saved.ProfileName, saved.ProviderId, saved.ModelId));

		// Naming nothing leaves the job to the project's Build profile.
		var namesNothing = Daily(JobScheduleType.RunJob, null);
		Assert.True(ArrivesValid(namesNothing));
		saved = await service.CreateAsync(namesNothing);
		Assert.Equal((null, null, null), (saved.ProfileId, saved.ProviderId, saved.ModelId));

		var ideaSchedule = Daily(JobScheduleType.GenerateIdeas, ideas.Id);
		Assert.True(ArrivesValid(ideaSchedule));
		saved = await service.CreateAsync(ideaSchedule);
		Assert.Equal(((Guid?)ideas.Id, "Grok ideas", (Guid?)grok.Id, "grok-4"), (saved.ProfileId, saved.ProfileName, saved.InferenceProviderId, saved.ModelId));

		// Ideas have to come from somewhere.
		Assert.False(ArrivesValid(Daily(JobScheduleType.GenerateIdeas, null)));
	}

	[Fact]
	public async Task CreateAsync_ComputesNextRunForDailySchedule()
	{
		await using var dbContext = CreateDbContext();
		var project = CreateProject();
		var provider = CreateProvider();
		dbContext.Projects.Add(project);
		dbContext.Providers.Add(provider);
		await dbContext.SaveChangesAsync();

		var service = new JobScheduleService(dbContext);
		var beforeCreate = DateTime.UtcNow;

		var created = await service.CreateAsync(new JobSchedule
		{
			ProjectId = project.Id,
			ProviderId = provider.Id,
			Prompt = "update dependencies",
			Frequency = JobScheduleFrequency.Daily,
			HourUtc = 9,
			MinuteUtc = 30
		});

		var expected = JobScheduleCalculator.CalculateNextRunUtc(created, beforeCreate);
		Assert.Equal(expected, created.NextRunAtUtc);
		Assert.True(created.IsEnabled);
	}

	[Fact]
	public async Task GetAllAsync_LinksEachScheduleToTheNewestJobItQueued()
	{
		await using var dbContext = CreateDbContext();
		var project = CreateProject();
		var provider = CreateProvider();
		dbContext.Projects.Add(project);
		dbContext.Providers.Add(provider);
		JobSchedule Hourly(string prompt) => new()
		{
			Id = Guid.NewGuid(),
			ProjectId = project.Id,
			ProviderId = provider.Id,
			Prompt = prompt,
			Frequency = JobScheduleFrequency.Hourly,
			NextRunAtUtc = DateTime.UtcNow.AddHours(1)
		};
		var withRuns = Hourly("check dependencies");
		var neverRan = Hourly("tidy the docs");
		dbContext.JobSchedules.AddRange(withRuns, neverRan);

		var firstRun = DateTime.UtcNow.AddHours(-3);
		Job Run(DateTime scheduledForUtc, JobStatus status) => new()
		{
			Id = Guid.NewGuid(),
			ProjectId = project.Id,
			ProviderId = provider.Id,
			GoalPrompt = withRuns.Prompt,
			Status = status,
			IsScheduled = true,
			JobScheduleId = withRuns.Id,
			ScheduledForUtc = scheduledForUtc,
			// Created out of order, so the newest run is the one it was scheduled for, not the last row.
			CreatedAt = firstRun.AddHours(5) - (scheduledForUtc - firstRun)
		};
		var newest = Run(firstRun.AddHours(2), JobStatus.Failed);
		dbContext.Jobs.AddRange(Run(firstRun, JobStatus.Completed), newest, Run(firstRun.AddHours(1), JobStatus.Completed));
		// A job nobody scheduled never counts.
		dbContext.Jobs.Add(new Job { Id = Guid.NewGuid(), ProjectId = project.Id, ProviderId = provider.Id, GoalPrompt = "by hand" });
		await dbContext.SaveChangesAsync();
		var service = new JobScheduleService(dbContext);

		var schedules = (await service.GetAllAsync()).ToDictionary(schedule => schedule.Id);

		Assert.Equal((newest.Id, JobStatus.Failed), (schedules[withRuns.Id].LastJobId, schedules[withRuns.Id].LastJobStatus));
		Assert.Equal((null, null), (schedules[neverRan.Id].LastJobId, schedules[neverRan.Id].LastJobStatus));

		// A single schedule, as saving or pausing one returns it, carries the link too.
		var single = await service.GetByIdAsync(withRuns.Id);
		Assert.Equal(newest.Id, single?.LastJobId);
	}

	[Fact]
	public void GetRunsUtc_ListsEachRunInTheRangeTheWayTheSchedulerStepsThem()
	{
		var newYork = DateTimeHelper.ResolveTimeZone("America/New_York");
		var from = new DateTime(2026, 3, 1, 5, 0, 0, DateTimeKind.Utc);
		var to = new DateTime(2026, 4, 1, 4, 0, 0, DateTimeKind.Utc);

		// Daily at 9:00 New York time keeps the wall clock across the March 8 change to daylight time.
		var daily = new JobSchedule { Frequency = JobScheduleFrequency.Daily, HourUtc = 9, NextRunAtUtc = new DateTime(2026, 1, 5, 14, 0, 0, DateTimeKind.Utc) };
		var dailyRuns = JobScheduleCalculator.GetRunsUtc(daily, from, to, newYork).ToList();
		Assert.Equal(31, dailyRuns.Count);
		Assert.Equal(new DateTime(2026, 3, 1, 14, 0, 0, DateTimeKind.Utc), dailyRuns[0]);
		Assert.Equal(new DateTime(2026, 3, 31, 13, 0, 0, DateTimeKind.Utc), dailyRuns[^1]);
		Assert.All(dailyRuns, run => Assert.Equal(9, TimeZoneInfo.ConvertTimeFromUtc(run, newYork).Hour));

		// A next run inside the range starts it there.
		daily.NextRunAtUtc = new DateTime(2026, 3, 20, 13, 0, 0, DateTimeKind.Utc);
		Assert.Equal(12, JobScheduleCalculator.GetRunsUtc(daily, from, to, newYork).Count());

		var weekly = new JobSchedule { Frequency = JobScheduleFrequency.Weekly, WeeklyDay = DayOfWeek.Monday, HourUtc = 6, NextRunAtUtc = new DateTime(2026, 1, 5, 11, 0, 0, DateTimeKind.Utc) };
		Assert.Equal([2, 9, 16, 23, 30], JobScheduleCalculator.GetRunsUtc(weekly, from, to, newYork).Select(run => TimeZoneInfo.ConvertTimeFromUtc(run, newYork).Day));

		// Day 31 falls on the last day of a shorter month.
		var monthly = new JobSchedule { Frequency = JobScheduleFrequency.Monthly, DayOfMonth = 31, HourUtc = 12, NextRunAtUtc = new DateTime(2026, 1, 31, 12, 0, 0, DateTimeKind.Utc) };
		Assert.Equal(
			[new DateTime(2026, 1, 31, 12, 0, 0, DateTimeKind.Utc), new DateTime(2026, 2, 28, 12, 0, 0, DateTimeKind.Utc), new DateTime(2026, 3, 31, 12, 0, 0, DateTimeKind.Utc)],
			JobScheduleCalculator.GetRunsUtc(monthly, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc), TimeZoneInfo.Utc));

		// An interval keeps the phase of its last run, skipped forward to the range.
		var everyFifteen = new JobSchedule { Frequency = JobScheduleFrequency.Minutes, IntervalMinutes = 15, NextRunAtUtc = new DateTime(2026, 2, 27, 23, 7, 0, DateTimeKind.Utc) };
		var minuteRuns = JobScheduleCalculator.GetRunsUtc(everyFifteen, from, to, newYork).ToList();
		Assert.Equal(new DateTime(2026, 3, 1, 5, 7, 0, DateTimeKind.Utc), minuteRuns[0]);
		Assert.Equal(TimeSpan.FromMinutes(15), minuteRuns[1] - minuteRuns[0]);
		Assert.Equal(100, JobScheduleCalculator.GetRunsUtc(everyFifteen, from, to, newYork, maxRuns: 100).Count());

		// A paused schedule doesn't run.
		daily.IsEnabled = false;
		Assert.Empty(JobScheduleCalculator.GetRunsUtc(daily, from, to, newYork));
	}

	[Fact]
	public async Task SetEnabledAsync_RecomputesFutureRunWhenResumingPausedSchedule()
	{
		await using var dbContext = CreateDbContext();
		var project = CreateProject();
		var provider = CreateProvider();
		dbContext.Projects.Add(project);
		dbContext.Providers.Add(provider);

		var schedule = new JobSchedule
		{
			Id = Guid.NewGuid(),
			ProjectId = project.Id,
			ProviderId = provider.Id,
			Prompt = "run maintenance",
			Frequency = JobScheduleFrequency.Hourly,
			MinuteUtc = 15,
			IsEnabled = false,
			NextRunAtUtc = DateTime.UtcNow.AddHours(-4)
		};
		dbContext.JobSchedules.Add(schedule);
		await dbContext.SaveChangesAsync();

		var service = new JobScheduleService(dbContext);
		var resumed = await service.SetEnabledAsync(schedule.Id, true);

		Assert.True(resumed.IsEnabled);
		Assert.True(resumed.NextRunAtUtc > DateTime.UtcNow.AddMinutes(-1));
		Assert.Null(resumed.LastError);
	}

	[Fact]
	public async Task CreateAsync_UsesConfiguredTimezoneForDailySchedule()
	{
		await using var dbContext = CreateDbContext();
		var project = CreateProject();
		var provider = CreateProvider();
		var timeZoneId = DateTimeHelper.ResolveTimeZone("America/New_York").Id;
		dbContext.Projects.Add(project);
		dbContext.Providers.Add(provider);
		dbContext.AppSettings.Add(new AppSettings
		{
			Id = Guid.NewGuid(),
			TimeZoneId = timeZoneId,
			UpdatedAt = DateTime.UtcNow
		});
		await dbContext.SaveChangesAsync();

		var service = new JobScheduleService(dbContext);
		var beforeCreate = DateTime.UtcNow;
		var timeZone = DateTimeHelper.ResolveTimeZone(timeZoneId);

		var created = await service.CreateAsync(new JobSchedule
		{
			ProjectId = project.Id,
			ProviderId = provider.Id,
			Prompt = "run daily review",
			Frequency = JobScheduleFrequency.Daily,
			HourUtc = 9,
			MinuteUtc = 15
		});

		var expected = JobScheduleCalculator.CalculateNextRunUtc(created, beforeCreate, timeZone);
		Assert.Equal(expected, created.NextRunAtUtc);
	}

	[Fact]
	public async Task ProcessDueSchedulesAsync_RunsOnTheSchedulesProfile_AndFallsBackWhenItCanNoLongerRun()
	{
		await using var dbContext = CreateDbContext();
		var project = CreateProject();
		var provider = CreateProvider();
		var switchedOff = CreateProvider();
		switchedOff.Name = "Switched off";
		switchedOff.IsDefault = false;
		switchedOff.IsEnabled = false;
		var build = new Profile { Id = Guid.NewGuid(), Name = "Build", ProviderId = provider.Id, ModelId = "build-model" };
		var nightly = new Profile { Id = Guid.NewGuid(), Name = "Nightly", ProviderId = provider.Id, ModelId = "night-model" };
		var stranded = new Profile { Id = Guid.NewGuid(), Name = "Stranded", ProviderId = switchedOff.Id };
		project.ProviderSelections.Add(new ProjectProvider { ProviderId = provider.Id, ProfileId = build.Id, PreferredModelId = "build-model", Priority = 0, IsEnabled = true });
		dbContext.Projects.Add(project);
		dbContext.Providers.AddRange(provider, switchedOff);
		dbContext.ProviderModels.AddRange(
			new ProviderModel { Id = Guid.NewGuid(), ProviderId = provider.Id, ModelId = "build-model", IsAvailable = true },
			new ProviderModel { Id = Guid.NewGuid(), ProviderId = provider.Id, ModelId = "night-model", IsAvailable = true });
		dbContext.Profiles.AddRange(build, nightly, stranded);

		var dueTime = DateTime.UtcNow.AddMinutes(-2);
		JobSchedule Due(string prompt, Guid? profileId, Guid? providerId) => new()
		{
			Id = Guid.NewGuid(),
			ProjectId = project.Id,
			ProfileId = profileId,
			ProviderId = providerId,
			Prompt = prompt,
			Frequency = JobScheduleFrequency.Hourly,
			MinuteUtc = dueTime.Minute,
			NextRunAtUtc = dueTime,
			IsEnabled = true
		};
		// The provider beside each profile is the copy the schedule keeps.
		dbContext.JobSchedules.AddRange(Due("on a profile", nightly.Id, provider.Id), Due("names nothing", null, null), Due("profile switched off", stranded.Id, switchedOff.Id));
		await dbContext.SaveChangesAsync();

		var jobService = new JobService(dbContext, new ServiceCollection().BuildServiceProvider());
		var processor = new JobScheduleProcessor(dbContext, jobService, new FakeIdeaService(), NullLogger<JobScheduleProcessor>.Instance);

		Assert.Equal(3, await processor.ProcessDueSchedulesAsync());

		var jobs = await dbContext.Jobs.AsNoTracking().ToDictionaryAsync(job => job.GoalPrompt);
		Assert.Equal(("Nightly", "night-model"), (jobs["on a profile"].ProfileName, jobs["on a profile"].ModelUsed));
		// Naming nothing, and naming a profile whose provider is off, both run as the project builds.
		Assert.Equal(("Build", "build-model"), (jobs["names nothing"].ProfileName, jobs["names nothing"].ModelUsed));
		Assert.Equal(("Build", provider.Id), (jobs["profile switched off"].ProfileName, jobs["profile switched off"].ProviderId));
	}

	[Fact]
	public async Task ProcessDueSchedulesAsync_CreatesOnlyOneJobPerScheduledRun()
	{
		await using var dbContext = CreateDbContext();
		var project = CreateProject();
		var provider = CreateProvider();
		dbContext.Projects.Add(project);
		dbContext.Providers.Add(provider);

		var dueTime = DateTime.UtcNow.AddMinutes(-2);
		var schedule = new JobSchedule
		{
			Id = Guid.NewGuid(),
			ProjectId = project.Id,
			ProviderId = provider.Id,
			Prompt = "check dependencies",
			Frequency = JobScheduleFrequency.Hourly,
			MinuteUtc = dueTime.Minute,
			NextRunAtUtc = dueTime,
			IsEnabled = true
		};
		dbContext.JobSchedules.Add(schedule);
		await dbContext.SaveChangesAsync();

		var serviceProvider = new ServiceCollection().BuildServiceProvider();
		var jobService = new JobService(dbContext, serviceProvider);
		var processor = new JobScheduleProcessor(dbContext, jobService, new FakeIdeaService(), NullLogger<JobScheduleProcessor>.Instance);

		var firstCount = await processor.ProcessDueSchedulesAsync();
		var secondCount = await processor.ProcessDueSchedulesAsync();

		Assert.Equal(1, firstCount);
		Assert.Equal(0, secondCount);
		Assert.Equal(1, await dbContext.Jobs.CountAsync(job => job.JobScheduleId == schedule.Id));
		var savedJob = await dbContext.Jobs.SingleAsync(job => job.JobScheduleId == schedule.Id);
		Assert.True(savedJob.IsScheduled);
		Assert.Equal(dueTime, savedJob.ScheduledForUtc);
	}

	[Fact]
	public async Task ProcessDueSchedulesAsync_GeneratesIdeasWithInferenceProvider()
	{
		await using var dbContext = CreateDbContext();
		var project = CreateProject();
		var inferenceProvider = new InferenceProvider
		{
			Id = Guid.NewGuid(),
			Name = "Local Ollama",
			Endpoint = "http://ollama:11434",
			IsEnabled = true
		};
		dbContext.Projects.Add(project);
		dbContext.InferenceProviders.Add(inferenceProvider);

		var dueTime = DateTime.UtcNow.AddMinutes(-2);
		var schedule = new JobSchedule
		{
			Id = Guid.NewGuid(),
			ProjectId = project.Id,
			ScheduleType = JobScheduleType.GenerateIdeas,
			InferenceProviderId = inferenceProvider.Id,
			ModelId = "qwen2.5-coder:7b",
			IdeaCount = 2,
			Frequency = JobScheduleFrequency.Hourly,
			MinuteUtc = dueTime.Minute,
			NextRunAtUtc = dueTime,
			IsEnabled = true
		};
		dbContext.JobSchedules.Add(schedule);
		await dbContext.SaveChangesAsync();

		var serviceProvider = new ServiceCollection().BuildServiceProvider();
		var jobService = new JobService(dbContext, serviceProvider);
		var ideaService = new CapturingIdeaService();
		var processor = new JobScheduleProcessor(dbContext, jobService, ideaService, NullLogger<JobScheduleProcessor>.Instance);

		var createdCount = await processor.ProcessDueSchedulesAsync();

		Assert.Equal(1, createdCount);
		Assert.NotNull(ideaService.LastRequest);
		Assert.Equal(project.Id, ideaService.LastProjectId);
		Assert.True(ideaService.LastRequest!.UseInference);
		Assert.Equal(inferenceProvider.Id, ideaService.LastRequest.ProviderId);
		Assert.Equal("qwen2.5-coder:7b", ideaService.LastRequest.ModelId);
		Assert.Equal(2, ideaService.LastRequest.IdeaCount);
		Assert.Contains("scheduler", ideaService.LastRequest.AdditionalContext, StringComparison.OrdinalIgnoreCase);
		Assert.Empty(await dbContext.Jobs.ToListAsync());
		var refreshed = await dbContext.JobSchedules.SingleAsync(item => item.Id == schedule.Id);
		Assert.Equal(dueTime, refreshed.LastRunAtUtc);
		Assert.Null(refreshed.LastError);
	}

	[Fact]
	public async Task ProcessDueSchedulesAsync_StoresSuggestionFailureMessageForIdeaGeneration()
	{
		await using var dbContext = CreateDbContext();
		var project = CreateProject();
		var inferenceProvider = new InferenceProvider
		{
			Id = Guid.NewGuid(),
			Name = "Local Ollama",
			Endpoint = "http://ollama:11434",
			IsEnabled = true
		};
		dbContext.Projects.Add(project);
		dbContext.InferenceProviders.Add(inferenceProvider);

		var dueTime = DateTime.UtcNow.AddMinutes(-2);
		var schedule = new JobSchedule
		{
			Id = Guid.NewGuid(),
			ProjectId = project.Id,
			ScheduleType = JobScheduleType.GenerateIdeas,
			InferenceProviderId = inferenceProvider.Id,
			IdeaCount = 1,
			Frequency = JobScheduleFrequency.Hourly,
			MinuteUtc = dueTime.Minute,
			NextRunAtUtc = dueTime,
			IsEnabled = true
		};
		dbContext.JobSchedules.Add(schedule);
		await dbContext.SaveChangesAsync();

		var serviceProvider = new ServiceCollection().BuildServiceProvider();
		var jobService = new JobService(dbContext, serviceProvider);
		var ideaService = new CapturingIdeaService
		{
			Result = new SuggestIdeasResult
			{
				Success = false,
				Stage = SuggestIdeasStage.GenerateFailed,
				Message = "Inference request failed."
			}
		};
		var processor = new JobScheduleProcessor(dbContext, jobService, ideaService, NullLogger<JobScheduleProcessor>.Instance);

		var createdCount = await processor.ProcessDueSchedulesAsync();

		Assert.Equal(0, createdCount);
		var refreshed = await dbContext.JobSchedules.SingleAsync(item => item.Id == schedule.Id);
		Assert.Equal("Inference request failed.", refreshed.LastError);
		Assert.Null(refreshed.LastRunAtUtc);
	}

	private VibeSwarmDbContext CreateDbContext() => new(_dbOptions);

	private static Project CreateProject() => new()
	{
		Id = Guid.NewGuid(),
		Name = $"Project-{Guid.NewGuid():N}",
		WorkingPath = "/tmp/scheduler-project"
	};

	private static Provider CreateProvider() => new()
	{
		Id = Guid.NewGuid(),
		Name = $"Provider-{Guid.NewGuid():N}",
		Type = ProviderType.Copilot,
		IsEnabled = true,
		IsDefault = true
	};

	private class FakeIdeaService : FakeIdeaServiceBase
	{
		public override Task<SuggestIdeasResult> SuggestIdeasFromCodebaseAsync(Guid projectId, SuggestIdeasRequest? request = null, CancellationToken cancellationToken = default)
			=> Task.FromResult(new SuggestIdeasResult { Success = true, Stage = SuggestIdeasStage.Success });
	}

	private sealed class CapturingIdeaService : FakeIdeaService
	{
		public Guid LastProjectId { get; private set; }
		public SuggestIdeasRequest? LastRequest { get; private set; }
		public SuggestIdeasResult Result { get; set; } = new() { Success = true, Stage = SuggestIdeasStage.Success };

		public override Task<SuggestIdeasResult> SuggestIdeasFromCodebaseAsync(Guid projectId, SuggestIdeasRequest? request = null, CancellationToken cancellationToken = default)
		{
			LastProjectId = projectId;
			LastRequest = request;
			return Task.FromResult(Result);
		}
	}

	public void Dispose()
	{
		_connection.Dispose();
	}
}
