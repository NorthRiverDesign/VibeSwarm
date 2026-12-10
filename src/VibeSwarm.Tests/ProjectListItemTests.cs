using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using VibeSwarm.Client.Components.Projects;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Tests;

public sealed class ProjectListItemTests
{
	[Fact]
	public async Task RenderedProjectListItem_ShowsLatestJobOnOneLineWithoutOutcomeGuidance()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IErrorBoundaryLogger, NoOpErrorBoundaryLogger>();

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(ProjectListItem.Project)] = new Project
				{
					Id = Guid.NewGuid(),
					Name = "Outcome project",
					IsActive = true
				},
				[nameof(ProjectListItem.Stats)] = new ProjectJobStats(),
				[nameof(ProjectListItem.LatestJob)] = new JobSummary
				{
					Id = Guid.NewGuid(),
					GoalPrompt = "Ship the release",
					Title = "Ship the release",
					Status = JobStatus.Completed,
					PullRequestNumber = 42,
					PullRequestUrl = "https://github.com/octo-org/octo-repo/pull/42",
					SessionSummary = "Polished the delivery summary for the latest project run.\nHidden detail.",
					CreatedAt = DateTime.UtcNow
				}
			});

			var output = await renderer.RenderComponentAsync<ProjectListItem>(parameters);
			return output.ToHtmlString();
		});

		Assert.Contains("Ship the release", html);
		Assert.DoesNotContain("Polished the delivery summary", html);
		Assert.DoesNotContain("PR #42 ready.", html);
		Assert.DoesNotContain("Review it and merge when the changes are approved.", html);
	}

	[Fact]
	public async Task RenderedProjectListItem_RunningJob_ShowsItsActivityHeadlineAndProgress()
	{
		var html = await RenderAsync(
		[
			new JobSummary { Id = Guid.NewGuid(), Title = "Queued behind it", Status = JobStatus.New, CreatedAt = DateTime.UtcNow },
			new JobSummary
			{
				Id = Guid.NewGuid(),
				Title = "Add the activity line",
				Status = JobStatus.Processing,
				ActivityHeadline = "Running tests…",
				ActivityProgress = "Step 2 of 5",
				CreatedAt = DateTime.UtcNow.AddMinutes(-10),
				StartedAt = DateTime.UtcNow.AddMinutes(-5)
			}
		]);

		Assert.Contains(">Running tests…<", html);
		Assert.Contains(">Step 2 of 5<", html);
		Assert.Contains("title=\"Add the activity line\"", html);
		Assert.DoesNotContain("Queued behind it", html);
	}

	[Fact]
	public async Task RenderedProjectListItem_RunningJobWithoutHeadline_ShowsItsTitle()
	{
		var html = await RenderAsync(
		[
			new JobSummary { Id = Guid.NewGuid(), Title = "Queued behind it", Status = JobStatus.New, CreatedAt = DateTime.UtcNow },
			new JobSummary { Id = Guid.NewGuid(), Title = "Running elsewhere", Status = JobStatus.Processing, CreatedAt = DateTime.UtcNow.AddMinutes(-10) }
		]);

		Assert.Contains(">Running elsewhere<", html);
		Assert.DoesNotContain("Queued behind it", html);
	}

	private static async Task<string> RenderAsync(List<JobSummary> activeJobs)
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IErrorBoundaryLogger, NoOpErrorBoundaryLogger>();

		await using var renderer = new HtmlRenderer(services.BuildServiceProvider(), NullLoggerFactory.Instance);

		var html = await renderer.Dispatcher.InvokeAsync(async () =>
		{
			var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(ProjectListItem.Project)] = new Project { Id = Guid.NewGuid(), Name = "Busy project", IsActive = true },
				[nameof(ProjectListItem.Stats)] = new ProjectJobStats(),
				[nameof(ProjectListItem.ActiveJobs)] = activeJobs
			});

			var output = await renderer.RenderComponentAsync<ProjectListItem>(parameters);
			return output.ToHtmlString();
		});

		return System.Net.WebUtility.HtmlDecode(html);
	}

	private sealed class NoOpErrorBoundaryLogger : IErrorBoundaryLogger
	{
		public ValueTask LogErrorAsync(Exception exception)
			=> ValueTask.CompletedTask;
	}
}
