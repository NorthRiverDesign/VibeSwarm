using System.Reflection;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using VibeSwarm.Client.Components.Common;
using VibeSwarm.Client.Components.Dashboard;
using VibeSwarm.Client.Components.Jobs;
using VibeSwarm.Client.Components.Projects;
using VibeSwarm.Client.Services;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.VersionControl;

namespace VibeSwarm.Tests;

/// <summary>What a running job uses, on its row in the projects list and on its own page.</summary>
public sealed class JobResourceUsageTests
{
	private static readonly Guid JobId = Guid.NewGuid();

	private static readonly SystemMetrics Reading = new()
	{
		IsSupported = true,
		Jobs =
		[
			new JobResourceUsage { JobId = JobId, CpuPercent = 25, MemoryBytes = 512L << 20, ReceivedBytesPerSecond = 2048, SentBytesPerSecond = 100 },
			new JobResourceUsage { JobId = Guid.NewGuid(), CpuPercent = 70, MemoryBytes = 900L << 20 }
		]
	};

	[Fact]
	public void ProjectsList_ShowsTheRunningJobsUsage_OnItsProjectOnly()
	{
		var busy = new Project { Id = Guid.NewGuid(), Name = "Busy", WorkingPath = "/src/busy", IsActive = true };
		var waiting = new Project { Id = Guid.NewGuid(), Name = "Waiting", WorkingPath = "/src/waiting", IsActive = true };
		var metrics = new FakeSystemMetricsService(Reading);
		using var context = CreateProjectsContext(metrics, [busy, waiting],
		[
			new JobSummary { Id = JobId, ProjectId = busy.Id, Title = "Run it", Status = JobStatus.Processing },
			new JobSummary { Id = Guid.NewGuid(), ProjectId = waiting.Id, Title = "Queued", Status = JobStatus.New }
		]);

		var view = context.Render<ProjectsView>();

		view.WaitForAssertion(() =>
		{
			var rows = view.FindComponents<ProjectListItem>().ToDictionary(row => row.Instance.Project.Name);
			var usage = Assert.Single(rows["Busy"].FindComponents<ResourceUsageLine>()).Markup;
			Assert.Contains("CPU 25%", usage);
			Assert.Contains("512 MB", usage);
			Assert.DoesNotContain("2 KB/s", usage);
			Assert.Empty(rows["Waiting"].FindComponents<ResourceUsageLine>());
		});
	}

	[Fact]
	public void ProjectsList_MeasuresNothing_WhileNoJobRuns()
	{
		var project = new Project { Id = Guid.NewGuid(), Name = "Waiting", WorkingPath = "/src/waiting", IsActive = true };
		var metrics = new FakeSystemMetricsService(Reading);
		using var context = CreateProjectsContext(metrics, [project],
			[new JobSummary { Id = JobId, ProjectId = project.Id, Title = "Queued", Status = JobStatus.New }]);

		var view = context.Render<ProjectsView>();

		view.WaitForAssertion(() => Assert.Contains("Queued", view.Markup));
		Assert.Equal(0, metrics.Reads);
		Assert.Empty(view.FindComponents<ResourceUsageLine>());
	}

	[Fact]
	public void JobHeader_ShowsTheJobsUsage_OnlyWhileItRuns()
	{
		var metrics = new FakeSystemMetricsService(Reading);
		using var context = new BunitContext();
		context.Services.AddSingleton<ISystemMetricsService>(metrics);

		var header = context.Render<JobHeaderSection>(parameters => parameters
			.Add(section => section.JobId, JobId)
			.Add(section => section.Status, JobStatus.New)
			.Add(section => section.CreatedAt, DateTime.UtcNow));
		Assert.Equal(0, metrics.Reads);

		header.Render(parameters => parameters.Add(section => section.Status, JobStatus.Processing));
		header.WaitForAssertion(() =>
		{
			var usage = header.FindComponent<ResourceUsageLine>().Markup;
			Assert.Contains("CPU 25%", usage);
			Assert.Contains("512 MB", usage);
			Assert.Contains("2 KB/s", usage);
		});

		header.Render(parameters => parameters.Add(section => section.Status, JobStatus.Completed));
		header.WaitForAssertion(() => Assert.Empty(header.FindComponents<ResourceUsageLine>()));
	}

	[Fact]
	public void JobHeader_LeavesUsageOut_ForAJobWithNothingToMeasure()
	{
		var metrics = new FakeSystemMetricsService(Reading);
		using var context = new BunitContext();
		context.Services.AddSingleton<ISystemMetricsService>(metrics);

		var header = context.Render<JobHeaderSection>(parameters => parameters
			.Add(section => section.JobId, Guid.NewGuid())
			.Add(section => section.Status, JobStatus.Processing)
			.Add(section => section.CreatedAt, DateTime.UtcNow));

		header.WaitForAssertion(() => Assert.Equal(1, metrics.Reads));
		Assert.Empty(header.FindComponents<ResourceUsageLine>());
	}

	[Fact]
	public void Poller_ClearsTheFigures_WhenAReadingFails_AndWhenItStops()
	{
		var metrics = new FakeSystemMetricsService(Reading);
		using var context = new BunitContext();
		context.Services.AddSingleton<ISystemMetricsService>(metrics);
		var reported = new List<SystemMetrics?>();

		var poller = context.Render<SystemMetricsPoller>(parameters => parameters
			.Add(component => component.IsActive, true)
			.Add(component => component.OnMeasured, EventCallback.Factory.Create<SystemMetrics?>(this, reported.Add)));
		poller.WaitForAssertion(() => Assert.Equal([Reading], reported));

		poller.Render(parameters => parameters.Add(component => component.IsActive, false));
		poller.WaitForAssertion(() => Assert.Equal([Reading, null], reported));

		metrics.Metrics = null;
		poller.Render(parameters => parameters.Add(component => component.IsActive, true));
		poller.WaitForAssertion(() => Assert.Equal([Reading, null, null], reported));
		Assert.Equal(2, metrics.Reads);
	}

	[Fact]
	public async Task Poller_DropsAReading_ThatArrivesAfterItStopped()
	{
		var pending = new TaskCompletionSource<SystemMetrics>();
		var metrics = new FakeSystemMetricsService(Reading) { Pending = pending.Task };
		using var context = new BunitContext();
		context.Services.AddSingleton<ISystemMetricsService>(metrics);
		var reported = new List<SystemMetrics?>();

		var poller = context.Render<SystemMetricsPoller>(parameters => parameters
			.Add(component => component.IsActive, true)
			.Add(component => component.OnMeasured, EventCallback.Factory.Create<SystemMetrics?>(this, reported.Add)));
		poller.Render(parameters => parameters.Add(component => component.IsActive, false));
		await poller.InvokeAsync(() => pending.SetResult(Reading));

		Assert.Equal([null], reported);
	}

	private static BunitContext CreateProjectsContext(ISystemMetricsService metrics, Project[] projects, JobSummary[] activeJobs)
	{
		var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;
		context.Services.AddSingleton<IProjectService>(new FakeProjectService(projects));
		context.Services.AddSingleton<IJobService>(new FakeJobService(activeJobs));
		context.Services.AddSingleton(metrics);
		context.Services.AddSingleton<NotificationService>();
		// The import dialog is held by @ref, so it renders for real; it calls nothing until opened.
		context.Services.AddSingleton(DispatchProxy.Create<IFileSystemService, UnusedService>());
		context.Services.AddSingleton(DispatchProxy.Create<ISettingsService, UnusedService>());
		context.ComponentFactories.AddStub<ProjectModal>();
		return context;
	}

	private sealed class FakeSystemMetricsService(SystemMetrics? metrics) : ISystemMetricsService
	{
		/// <summary>What a reading returns; null makes it fail.</summary>
		public SystemMetrics? Metrics { get; set; } = metrics;

		public Task<SystemMetrics>? Pending { get; init; }

		public int Reads { get; private set; }

		public Task<SystemMetrics> GetAsync(CancellationToken cancellationToken = default)
		{
			Reads++;
			return Pending
				?? (Metrics is null ? Task.FromException<SystemMetrics>(new HttpRequestException("offline")) : Task.FromResult(Metrics));
		}
	}

	private sealed class FakeProjectService(Project[] projects) : FakeProjectServiceBase
	{
		public override Task<IEnumerable<ProjectFolder>> GetFoldersAsync(CancellationToken cancellationToken = default)
			=> Task.FromResult<IEnumerable<ProjectFolder>>([]);

		public override Task<IEnumerable<ProjectWithStats>> GetAllWithStatsAsync(CancellationToken cancellationToken = default)
			=> Task.FromResult(projects.Select(project => new ProjectWithStats { Project = project }));
	}

	private sealed class FakeJobService(JobSummary[] activeJobs) : FakeJobServiceBase
	{
		public override Task<IEnumerable<JobSummary>> GetActiveJobsAsync(CancellationToken cancellationToken = default)
			=> Task.FromResult<IEnumerable<JobSummary>>(activeJobs);
	}

	public class UnusedService : DispatchProxy
	{
		protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
			=> throw new NotSupportedException(targetMethod?.Name);
	}
}
