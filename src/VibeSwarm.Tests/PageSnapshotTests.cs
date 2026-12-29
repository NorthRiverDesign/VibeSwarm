using System.Net;
using System.Reflection;
using System.Text;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using VibeSwarm.Client.Components.Common.Primitives;
using VibeSwarm.Client.Pages;
using VibeSwarm.Client.Services;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Tests;

/// <summary>
/// Opening a list page again draws what it last showed while it reloads, instead of a spinner.
/// </summary>
public sealed class PageSnapshotTests
{
	private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);
	private static readonly Guid FolderId = Guid.NewGuid();

	[Fact]
	public Task Profiles() => ShowsTheLastVisitWhileReloading<Profiles>();

	[Fact]
	public Task Skills() => ShowsTheLastVisitWhileReloading<Skills>();

	[Fact]
	public Task Templates() => ShowsTheLastVisitWhileReloading<Templates>();

	[Fact]
	public Task Scheduler() => ShowsTheLastVisitWhileReloading<Scheduler>();

	[Fact]
	public Task Deployments() => ShowsTheLastVisitWhileReloading<Deployments>();

	[Fact]
	public Task Swarm() => ShowsTheLastVisitWhileReloading<Swarm>();

	[Fact]
	public Task Providers() => ShowsTheLastVisitWhileReloading<Providers>();

	[Fact]
	public Task FolderDetail() => ShowsTheLastVisitWhileReloading<ProjectFolderDetail>(
		parameters => parameters.Add(page => page.FolderId, FolderId));

	[Fact]
	public async Task FolderDetail_NeverShowsAnotherFoldersSnapshot()
	{
		var server = new Server { Name = "Before" };
		using var context = CreateContext(server);
		var first = context.Render<ProjectFolderDetail>(parameters => parameters.Add(page => page.FolderId, FolderId));
		first.WaitForAssertion(() => Assert.Contains("Before", first.Markup), WaitTimeout);
		await context.DisposeComponentsAsync();

		server.Gate = new TaskCompletionSource();
		var other = context.Render<ProjectFolderDetail>(parameters => parameters.Add(page => page.FolderId, Guid.NewGuid()));

		Assert.NotEmpty(other.FindComponents<LoadingSpinner>());
		Assert.DoesNotContain("Before", other.Markup);
		server.Gate.SetResult();
	}

	private static async Task ShowsTheLastVisitWhileReloading<TPage>(Action<ComponentParameterCollectionBuilder<TPage>>? parameters = null)
		where TPage : class, IComponent
	{
		var server = new Server { Name = "Before" };
		using var context = CreateContext(server);
		var first = context.Render(parameters ?? (_ => { }));
		first.WaitForAssertion(() => Assert.Contains("Before", first.Markup), WaitTimeout);
		// Leaving the page disposes it, as navigating away does.
		await context.DisposeComponentsAsync();

		server.Name = "After";
		server.Gate = new TaskCompletionSource();
		var second = context.Render(parameters ?? (_ => { }));

		Assert.Contains("Before", second.Markup);
		Assert.Empty(second.FindComponents<LoadingSpinner>());

		server.Gate.SetResult();
		second.WaitForAssertion(() =>
		{
			Assert.Contains("After", second.Markup);
			Assert.DoesNotContain("Before", second.Markup);
		}, WaitTimeout);
	}

	private static BunitContext CreateContext(Server server)
	{
		var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;
		context.Services.AddLogging();
		context.Services.AddSingleton<ViewSnapshotCache>();
		context.Services.AddSingleton<NotificationService>();
		context.Services.AddSingleton(new HttpProviderService(new HttpClient(new ServerHandler(server)) { BaseAddress = new Uri("http://localhost") }));
		context.Services.AddSingleton(new HttpSkillInstallerService(new HttpClient(new ServerHandler(server)) { BaseAddress = new Uri("http://localhost") }));
		Add<IProfileService>();
		Add<ISkillService>();
		Add<IJobTemplateService>();
		Add<IJobScheduleService>();
		Add<IJobService>();
		Add<IProjectReleaseService>();
		Add<ISwarmService>();
		Add<ILeadService>();
		Add<IProviderService>();
		Add<ICommonProviderSetupService>();
		Add<IProviderSignInService>();
		Add<IProjectService>();
		Add<IInferenceProviderService>();
		Add<IFileSystemService>();
		// Read once for the whole app, so it isn't part of what a page waits for.
		context.Services.AddSingleton(SwarmPageTests.EmptyResultProxy.Create<ISettingsService>());
		context.Services.AddSingleton(services => new AppTimeZoneService(services.GetRequiredService<ISettingsService>(), NullLogger<AppTimeZoneService>.Instance));
		return context;

		void Add<TService>() where TService : class
		{
			var service = DispatchProxy.Create<TService, ServerProxy>();
			((ServerProxy)(object)service).Server = server;
			context.Services.AddSingleton(service);
		}
	}

	/// <summary>Answers every read with one item called <see cref="Name"/>, once <see cref="Gate"/> opens.</summary>
	public sealed class Server
	{
		public string Name { get; set; } = string.Empty;

		public TaskCompletionSource? Gate { get; set; }

		public Task WaitAsync() => Gate?.Task ?? Task.CompletedTask;

		public object? Answer(Type type)
		{
			var project = new Project { Id = Guid.NewGuid(), Name = Name, FolderId = FolderId, IsActive = true };
			object? answer = true switch
			{
				_ when type == typeof(IEnumerable<Profile>) => new[] { new Profile { Id = Guid.NewGuid(), Name = Name } },
				_ when type == typeof(IEnumerable<Skill>) => new[] { new Skill { Id = Guid.NewGuid(), Name = Name, Content = "x" } },
				_ when type == typeof(IEnumerable<JobTemplate>) => new[] { new JobTemplate { Id = Guid.NewGuid(), Name = Name, GoalPrompt = "x" } },
				_ when type == typeof(IEnumerable<JobSchedule>) => new[] { new JobSchedule { Id = Guid.NewGuid(), Prompt = Name, Project = project } },
				_ when type == typeof(List<ProjectDeployment>) => new List<ProjectDeployment> { new() { ProjectId = project.Id, ProjectName = Name, PendingCount = 1 } },
				_ when type == typeof(SwarmOverview) => new SwarmOverview { Projects = [new FleetProject { ProjectId = project.Id, Name = Name }] },
				_ when type == typeof(IEnumerable<Provider>) => new[] { new Provider { Id = Guid.NewGuid(), Name = Name, Type = ProviderType.Claude, IsEnabled = true } },
				_ when type == typeof(IReadOnlyList<CommonProviderSetupStatus>) || type == typeof(IEnumerable<CommonProviderSetupStatus>) =>
					new[] { new CommonProviderSetupStatus { ProviderType = ProviderType.Claude, DisplayName = "Claude Code", IsInstalled = true, IsAuthenticated = true } },
				_ when type == typeof(IEnumerable<ProjectFolder>) => new[] { new ProjectFolder { Id = FolderId, Name = "Folder" } },
				_ when type == typeof(IEnumerable<ProjectWithStats>) => new[] { new ProjectWithStats { Project = project, Stats = new ProjectJobStats() } },
				_ => null
			};

			if (answer is null && type.IsGenericType && type.GetGenericArguments().Length == 1)
			{
				var empty = Array.CreateInstance(type.GetGenericArguments()[0], 0);
				return type.IsInstanceOfType(empty) ? empty : null;
			}

			return answer;
		}
	}

	public class ServerProxy : DispatchProxy
	{
		public Server Server { get; set; } = new();

		protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
		{
			var returnType = targetMethod!.ReturnType;
			return returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>)
				? typeof(ServerProxy).GetMethod(nameof(AnswerAsync), BindingFlags.Instance | BindingFlags.NonPublic)!
					.MakeGenericMethod(returnType.GetGenericArguments())
					.Invoke(this, null)
				: returnType == typeof(Task) ? Task.CompletedTask : null;
		}

		private async Task<TResult?> AnswerAsync<TResult>()
		{
			await Server.WaitAsync();
			return (TResult?)Server.Answer(typeof(TResult));
		}
	}

	private sealed class ServerHandler(Server server) : HttpMessageHandler
	{
		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			await server.WaitAsync();
			return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
		}
	}
}
