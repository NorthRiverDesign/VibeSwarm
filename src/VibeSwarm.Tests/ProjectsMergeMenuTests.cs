using System.Reflection;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using VibeSwarm.Client.Components.Projects;
using VibeSwarm.Client.Services;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.VersionControl;
using VibeSwarm.Shared.VersionControl.Models;

namespace VibeSwarm.Tests;

/// <summary>The projects list's per-row "Merge branch…", for deploying a finished job's work.</summary>
public sealed class ProjectsMergeMenuTests
{
	private readonly Project _api = new()
	{
		Id = Guid.NewGuid(),
		Name = "Api",
		WorkingPath = "/src/api",
		IsActive = true,
		ReleaseBranch = "main",
		DefaultTargetBranch = "deploy"
	};

	private readonly Project _web = new() { Id = Guid.NewGuid(), Name = "Web", WorkingPath = "/src/web", IsActive = true, DefaultTargetBranch = "deploy" };
	private readonly Project _notes = new() { Id = Guid.NewGuid(), Name = "Notes", WorkingPath = "/src/notes", IsActive = true };

	[Fact]
	public void RowMenu_MergesTheCheckoutsBranchIntoItsReleaseBranch_ThenCloses()
	{
		var git = new RecordingVersionControlService();
		using var context = CreateContext(git, new FakeJobService(), Git(_api), NotGit(_notes));

		var view = context.Render<ProjectsView>();

		Assert.Empty(view.FindAll("button[aria-label='Notes actions']"));
		Assert.Empty(view.FindAll("dialog"));
		MergeItem(view).Click();

		// The release branch is preferred over the default target branch.
		view.WaitForAssertion(() => Assert.Contains("can be merged into 'main'", view.Find("dialog").TextContent));
		Assert.Equal([("/src/api", "develop", "main")], git.Previews);

		view.FindAll("dialog button").Single(button => button.TextContent.Contains("Merge & Push")).Click();

		view.WaitForAssertion(() => Assert.Empty(view.FindAll("dialog")));
		Assert.Equal([("/src/api", "develop", "main", true)], git.Merges);
		var toast = Assert.Single(context.Services.GetRequiredService<NotificationService>().Notifications);
		Assert.Equal(NotificationType.Success, toast.Type);
		Assert.Contains("Merged 'develop' into 'main'.", toast.Message);
	}

	[Fact]
	public void RowMenu_MergeStaysAvailableWhileAJobUsesTheCheckout()
	{
		var git = new RecordingVersionControlService();
		var jobs = new FakeJobService { ActiveJobs = [new JobSummary { Id = Guid.NewGuid(), ProjectId = _api.Id, Status = JobStatus.Processing }] };
		using var context = CreateContext(git, jobs, Git(_api));

		var view = context.Render<ProjectsView>();

		var sync = view.FindAll(".list-group button.menu-item").Single(button => button.TextContent.Trim() == "Sync with origin");
		Assert.True(sync.HasAttribute("disabled"));
		Assert.False(MergeItem(view).HasAttribute("disabled"));

		MergeItem(view).Click();

		view.WaitForAssertion(() => Assert.Equal([("/src/api", "develop", "main")], git.Previews));
	}

	[Fact]
	public void RowMenu_OneDialogServesEachRow_NamingTheProjectItMerges()
	{
		var git = new RecordingVersionControlService();
		using var context = CreateContext(git, new FakeJobService(), Git(_api), Git(_web));

		var view = context.Render<ProjectsView>();

		MergeItem(view, "Api").Click();
		view.WaitForAssertion(() => Assert.Contains("can be merged into 'main'", view.Find("dialog").TextContent));
		Assert.Contains("Merge Branch · Api", view.Find("dialog").TextContent);
		view.FindAll("dialog button").Single(button => button.TextContent.Trim() == "Cancel").Click();
		view.WaitForAssertion(() => Assert.Empty(view.FindAll("dialog")));

		MergeItem(view, "Web").Click();

		// Web has no release branch, so its default target branch is preselected.
		view.WaitForAssertion(() => Assert.Contains("can be merged into 'deploy'", view.Find("dialog").TextContent));
		Assert.Contains("Merge Branch · Web", view.Find("dialog").TextContent);
		Assert.Equal(("/src/web", "develop", "deploy"), git.Previews[^1]);
		Assert.Empty(git.Merges);
	}

	private static AngleSharp.Dom.IElement MergeItem(IRenderedComponent<ProjectsView> view, string projectName = "Api")
		=> view.Find($"button[aria-label='{projectName} actions']").ParentElement!
			.QuerySelectorAll("button.menu-item").Single(button => button.TextContent.Trim() == "Merge branch…");

	private static ProjectWithStats Git(Project project) => new() { Project = project, CurrentBranch = "develop" };

	private static ProjectWithStats NotGit(Project project) => new() { Project = project };

	private static BunitContext CreateContext(RecordingVersionControlService git, FakeJobService jobs, params ProjectWithStats[] projects)
	{
		var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;
		context.Services.AddSingleton<IProjectService>(new FakeProjectService(projects));
		context.Services.AddSingleton<IJobService>(jobs);
		context.Services.AddSingleton<IVersionControlService>(git);
		context.Services.AddSingleton<NotificationService>();
		// The import dialog is held by @ref, so it renders for real; it calls nothing until opened.
		context.Services.AddSingleton(DispatchProxy.Create<IFileSystemService, UnusedService>());
		context.Services.AddSingleton(DispatchProxy.Create<ISettingsService, UnusedService>());
		context.ComponentFactories.AddStub<ProjectModal>();
		return context;
	}

	private sealed class FakeProjectService(ProjectWithStats[] projects) : FakeProjectServiceBase
	{
		public override Task<IEnumerable<ProjectFolder>> GetFoldersAsync(CancellationToken cancellationToken = default)
			=> Task.FromResult<IEnumerable<ProjectFolder>>([]);

		public override Task<IEnumerable<ProjectWithStats>> GetAllWithStatsAsync(CancellationToken cancellationToken = default)
			=> Task.FromResult<IEnumerable<ProjectWithStats>>(projects);
	}

	private sealed class FakeJobService : FakeJobServiceBase
	{
		public List<JobSummary> ActiveJobs { get; set; } = [];

		public override Task<IEnumerable<JobSummary>> GetActiveJobsAsync(CancellationToken cancellationToken = default)
			=> Task.FromResult<IEnumerable<JobSummary>>(ActiveJobs);
	}

	private sealed class RecordingVersionControlService : FakeVersionControlServiceBase
	{
		public List<(string Path, string Source, string Target)> Previews { get; } = [];
		public List<(string Path, string Source, string Target, bool Push)> Merges { get; } = [];

		public override Task<string?> GetCurrentBranchAsync(string workingDirectory, CancellationToken cancellationToken = default)
			=> Task.FromResult<string?>("develop");

		public override Task<IReadOnlyList<GitBranchInfo>> GetBranchesAsync(string workingDirectory, bool includeRemote = true, CancellationToken cancellationToken = default)
			=> Task.FromResult<IReadOnlyList<GitBranchInfo>>(
			[
				new GitBranchInfo { Name = "develop", ShortName = "develop", IsCurrent = true },
				new GitBranchInfo { Name = "deploy", ShortName = "deploy" },
				new GitBranchInfo { Name = "main", ShortName = "main" }
			]);

		public override Task<bool> HasUncommittedChangesAsync(string workingDirectory, CancellationToken cancellationToken = default)
			=> Task.FromResult(false);

		public override Task<bool> IsGitHubCliAvailableAsync(CancellationToken cancellationToken = default)
			=> Task.FromResult(false);

		public override Task<GitOperationResult> PreviewMergeBranchAsync(string workingDirectory, string sourceBranch, string targetBranch, string remoteName = "origin", CancellationToken cancellationToken = default)
		{
			Previews.Add((workingDirectory, sourceBranch, targetBranch));
			return Task.FromResult(GitOperationResult.Succeeded(
				output: $"'{sourceBranch}' can be merged into '{targetBranch}' without conflicts.",
				changedFilesCount: 2));
		}

		public override Task<GitOperationResult> MergeBranchAsync(string workingDirectory, string sourceBranch, string targetBranch, string remoteName = "origin", Action<string>? progressCallback = null, CancellationToken cancellationToken = default, bool pushAfterMerge = true, IReadOnlyList<MergeConflictResolution>? conflictResolutions = null, bool preferRemoteSource = false)
		{
			Merges.Add((workingDirectory, sourceBranch, targetBranch, pushAfterMerge));
			return Task.FromResult(GitOperationResult.Succeeded(branchName: sourceBranch, targetBranch: targetBranch));
		}
	}

	public class UnusedService : DispatchProxy
	{
		protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
			=> throw new NotSupportedException(targetMethod?.Name);
	}
}
