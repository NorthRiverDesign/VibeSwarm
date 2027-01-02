using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using VibeSwarm.Client.Components.Common;
using VibeSwarm.Client.Components.Common.Primitives;
using VibeSwarm.Client.Components.Jobs;
using VibeSwarm.Client.Services;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.Validation;
using VibeSwarm.Shared.VersionControl.Models;

namespace VibeSwarm.Tests;

public sealed class CreateJobModalTests
{
	[Fact]
	public void CreateJobModal_RendersTemplateLibraryControls()
	{
		using var context = new BunitContext();
		context.JSInterop.SetupModule(ModalDialog.InteropModulePath).Mode = JSRuntimeMode.Loose;
		context.Services.AddSingleton<IProjectService>(new FakeProjectService([]));
		context.Services.AddSingleton<IJobTemplateService>(new FakeJobTemplateService());
		context.Services.AddSingleton<NotificationService>();

		var provider = new Provider
		{
			Id = Guid.NewGuid(),
			Name = "GitHub Copilot",
			Type = ProviderType.Copilot,
			IsEnabled = true
		};
		var template = new JobTemplate
		{
			Id = Guid.NewGuid(),
			Name = "Fix bug",
			GoalPrompt = "Fix the reported defect",
			ProviderId = provider.Id
		};

		var cut = context.Render<CreateJobModal>(parameters => parameters
			.Add(component => component.IsVisible, true)
			.Add(component => component.JobModel, new Job())
			.Add(component => component.Branches, new List<GitBranchInfo>())
			.Add(component => component.TemplateLibrary, [template]));

		Assert.Contains("Template library", cut.Markup);
		Assert.Contains("Start from scratch...", cut.Markup);
		Assert.Contains("Fix bug", cut.Markup);
		Assert.Contains("Save as Template", cut.Markup);
	}

	[Fact]
	public void CreateJobModal_GoalPromptLongerThanTwoThousandCharacters_CountsAndSubmits()
	{
		using var context = CreateGoalPromptContext();
		var provider = new Provider { Id = Guid.NewGuid(), Name = "GitHub Copilot", Type = ProviderType.Copilot, IsEnabled = true };
		var submitted = false;
		var job = new Job { ProviderId = provider.Id };
		var cut = RenderGoalPromptModal(context, provider, job, () => submitted = true);
		UseRawText(cut);

		Assert.Equal($"0/{ValidationLimits.JobGoalPromptMaxLength:N0} characters", cut.Find("#goalPromptLength").TextContent);
		Assert.Equal(ValidationLimits.JobGoalPromptMaxLength.ToString(), cut.Find("#goalPrompt").GetAttribute("maxlength"));

		var prompt = new string('a', 5000);
		EnterRawGoal(cut, prompt);

		Assert.Equal($"{5000:N0}/{ValidationLimits.JobGoalPromptMaxLength:N0} characters", cut.Find("#goalPromptLength").TextContent);

		cut.Find("form").Submit();

		Assert.True(submitted);
		Assert.Equal(prompt, job.GoalPrompt);
	}

	[Fact]
	public void CreateJobModal_GoalWrittenAsSections_SubmitsTaggedPromptThatInstancesCanSplit()
	{
		using var context = CreateGoalPromptContext();
		var provider = new Provider { Id = Guid.NewGuid(), Name = "GitHub Copilot", Type = ProviderType.Copilot, IsEnabled = true };
		var job = new Job();
		var cut = RenderGoalPromptModal(context, provider, job, () => { });
		cut.Find("#instances").Change("2");

		cut.Find("textarea[id^='goalPrompt-summary']").Input("Tidy the settings page");
		cut.Find("textarea[id^='goalPrompt-objective']").Input("Group related settings");
		Assert.Contains("This goal has no objectives or list to split yet, so it runs once.", cut.Markup);
		cut.Find("button[aria-label='Add Objective']").Click();
		cut.FindAll("textarea[id^='goalPrompt-objective']")[1].Input("Drop unused ones");

		Assert.DoesNotContain("so it runs once", cut.Markup);
		cut.Find("form").Submit();
		Assert.Equal(
			"<summary>Tidy the settings page</summary>\n<objective>Group related settings</objective>\n<objective>Drop unused ones</objective>",
			job.GoalPrompt);
	}

	[Fact]
	public void CreateJobModal_ApplyingATemplate_ShowsItsPromptTheWayItWasWritten()
	{
		using var context = CreateGoalPromptContext();
		var tagged = new JobTemplate { Id = Guid.NewGuid(), Name = "Tagged", GoalPrompt = "<summary>Check the forms</summary>\n<objective>Label every field</objective>" };
		var plain = new JobTemplate { Id = Guid.NewGuid(), Name = "Plain", GoalPrompt = "Bring dependencies up to date." };
		var cut = context.Render<CreateJobModal>(parameters => parameters
			.Add(component => component.IsVisible, true)
			.Add(component => component.JobModel, new Job())
			.Add(component => component.Branches, new List<GitBranchInfo>())
			.Add(component => component.TemplateLibrary, [tagged, plain]));

		cut.Find("#jobTemplate").Change(plain.Id.ToString());
		Assert.Equal(plain.GoalPrompt, cut.Find("#goalPrompt").GetAttribute("value"));

		cut.Find("#jobTemplate").Change(tagged.Id.ToString());
		Assert.Empty(cut.FindAll("#goalPrompt"));
		Assert.Equal("Label every field", cut.Find("textarea[id^='goalPrompt-objective']").GetAttribute("value"));
	}

	[Fact]
	public void CreateJobModal_GoalPromptOverTheLimit_IsRejected()
	{
		using var context = CreateGoalPromptContext();
		var provider = new Provider { Id = Guid.NewGuid(), Name = "GitHub Copilot", Type = ProviderType.Copilot, IsEnabled = true };
		var submitted = false;
		var cut = RenderGoalPromptModal(context, provider, new Job { ProviderId = provider.Id }, () => submitted = true);

		EnterRawGoal(cut, new string('a', ValidationLimits.JobGoalPromptMaxLength + 1));
		cut.Find("form").Submit();

		Assert.False(submitted);
		Assert.Contains("fg-danger", cut.Find("#goalPromptLength").ClassList);
		Assert.Contains($"Goal prompt must be {ValidationLimits.JobGoalPromptMaxLength:N0} characters or fewer.", cut.Markup);
	}

	[Fact]
	public void CreateJobModal_TypingAGoalPrompt_ClearsTheRequiredMessage()
	{
		using var context = CreateGoalPromptContext();
		var provider = new Provider { Id = Guid.NewGuid(), Name = "GitHub Copilot", Type = ProviderType.Copilot, IsEnabled = true };
		var cut = RenderGoalPromptModal(context, provider, new Job(), () => { });

		cut.Find("form").Submit();
		Assert.Contains("Goal prompt is required.", cut.Markup);

		EnterRawGoal(cut, "Fix the flaky test");

		Assert.DoesNotContain("Goal prompt is required.", cut.Markup);
	}

	[Fact]
	public void CreateJobModal_StartsOnTheProjectsBuildProfile_AndAsksForNoProviderOrModel()
	{
		using var context = CreateGoalPromptContext();
		var (claude, copilot) = (NewProvider("Claude", ProviderType.Claude, isDefault: true), NewProvider("GitHub Copilot", ProviderType.Copilot));
		var claudeDefault = new Profile { Id = Guid.NewGuid(), Name = "Claude", ProviderId = claude.Id, Provider = claude, IsProviderDefault = true };
		var build = new Profile { Id = Guid.NewGuid(), Name = "Deep thinker", ProviderId = copilot.Id, Provider = copilot, ModelId = "gpt-5", ReasoningEffort = "high" };
		context.Services.AddSingleton<IProfileService>(new FakeProfileService(claudeDefault, build));
		var project = new Project
		{
			Id = Guid.NewGuid(),
			Name = "VibeSwarm",
			ProviderSelections = [new ProjectProvider { ProviderId = copilot.Id, ProfileId = build.Id, IsEnabled = true }]
		};
		var submitted = false;
		var job = new Job();
		var cut = context.Render<CreateJobModal>(parameters => parameters
			.Add(component => component.IsVisible, true)
			.Add(component => component.JobModel, job)
			.Add(component => component.Project, project)
			.Add(component => component.Branches, new List<GitBranchInfo>())
			.Add(component => component.TemplateLibrary, [])
			.Add(component => component.OnSubmit, EventCallback.Factory.Create(this, () => submitted = true)));

		// One choice, already on the profile the project builds with, and saying what that is.
		Assert.Equal(build.Id.ToString(), cut.Find("#jobProfile").GetAttribute("value"));
		Assert.Contains("GitHub Copilot · gpt-5 · high", cut.Markup);
		Assert.Equal(["Deep thinker", "Claude"], cut.FindAll("#jobProfile option").Select(option => option.TextContent));
		Assert.Empty(cut.FindAll("#provider"));
		Assert.Empty(cut.FindAll("#model"));
		Assert.Empty(cut.FindAll("#reasoning"));

		EnterRawGoal(cut, "Fix the flaky test");
		cut.Find("form").Submit();

		// The job names the profile and leaves the provider, model and reasoning to the server.
		Assert.True(submitted);
		Assert.Equal(build.Id, job.ProfileId);
		Assert.Equal((Guid.Empty, null, null), (job.ProviderId, job.ModelUsed, job.ReasoningEffort));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void CreateJobModal_OnATeamProject_OffersToLetTheBuilderWorkTheJobAlone(bool turnTheTeamOff)
	{
		using var context = CreateGoalPromptContext();
		var claude = NewProvider("Claude", ProviderType.Claude, isDefault: true);
		context.Services.AddSingleton<IProfileService>(new FakeProfileService(
			new Profile { Id = Guid.NewGuid(), Name = "Claude", ProviderId = claude.Id, Provider = claude, IsProviderDefault = true }));
		var job = new Job();
		var cut = context.Render<CreateJobModal>(parameters => parameters
			.Add(component => component.IsVisible, true)
			.Add(component => component.JobModel, job)
			.Add(component => component.Project, new Project { Id = Guid.NewGuid(), Name = "Team project", TeamEnabled = true })
			.Add(component => component.Branches, new List<GitBranchInfo>())
			.Add(component => component.TemplateLibrary, [])
			.Add(component => component.OnSubmit, EventCallback.Factory.Create(this, () => { })));

		// On by default: the project works as a team.
		Assert.True(cut.Find("#jobWorkAsTeam").HasAttribute("checked"));
		Assert.Contains("The Lead plans this job into steps", cut.Markup);
		if (turnTheTeamOff)
		{
			cut.Find("#jobWorkAsTeam").Change(false);
			Assert.Contains("The builder works this job alone", cut.Markup);
		}

		EnterRawGoal(cut, "Fix the flaky test");
		cut.Find("form").Submit();

		Assert.Equal(turnTheTeamOff, job.RunSolo);
	}

	[Fact]
	public void CreateJobModal_OnAProjectWithoutATeam_HasNoTeamSwitch()
	{
		using var context = CreateGoalPromptContext();
		var claude = NewProvider("Claude", ProviderType.Claude, isDefault: true);
		context.Services.AddSingleton<IProfileService>(new FakeProfileService(
			new Profile { Id = Guid.NewGuid(), Name = "Claude", ProviderId = claude.Id, Provider = claude, IsProviderDefault = true }));
		var cut = context.Render<CreateJobModal>(parameters => parameters
			.Add(component => component.IsVisible, true)
			.Add(component => component.JobModel, new Job())
			.Add(component => component.Project, new Project { Id = Guid.NewGuid(), Name = "Solo project" })
			.Add(component => component.Branches, new List<GitBranchInfo>())
			.Add(component => component.TemplateLibrary, [])
			.Add(component => component.OnSubmit, EventCallback.Factory.Create(this, () => { })));

		Assert.Empty(cut.FindAll("#jobWorkAsTeam"));
	}

	[Fact]
	public void CreateJobModal_PickingAProfileAndInstances_NamesItOnTheJobAndAsksForCopies()
	{
		using var context = CreateGoalPromptContext();
		var (claude, copilot) = (NewProvider("Claude", ProviderType.Claude, isDefault: true), NewProvider("GitHub Copilot", ProviderType.Copilot));
		var claudeDefault = new Profile { Id = Guid.NewGuid(), Name = "Claude", ProviderId = claude.Id, Provider = claude, IsProviderDefault = true };
		var profile = new Profile { Id = Guid.NewGuid(), Name = "Fast fixer", ProviderId = copilot.Id, Provider = copilot, ModelId = "gpt-5", ReasoningEffort = "high" };
		// A profile that only answers questions, and one on a provider that is off, can't run a job.
		var answers = new Profile { Id = Guid.NewGuid(), Name = "Grok", InferenceProviderId = Guid.NewGuid(), InferenceProvider = new InferenceProvider { Name = "Grok", IsEnabled = true } };
		var off = new Profile { Id = Guid.NewGuid(), Name = "Switched off", ProviderId = Guid.NewGuid(), Provider = new Provider { Name = "OpenCode", Type = ProviderType.OpenCode, IsEnabled = false } };
		context.Services.AddSingleton<IProfileService>(new FakeProfileService(claudeDefault, profile, answers, off));
		var submitted = false;
		var job = new Job();
		var cut = context.Render<CreateJobModal>(parameters => parameters
			.Add(component => component.IsVisible, true)
			.Add(component => component.JobModel, job)
			.Add(component => component.Branches, new List<GitBranchInfo>())
			.Add(component => component.TemplateLibrary, [])
			.Add(component => component.OnSubmit, EventCallback.Factory.Create(this, () => submitted = true)));

		Assert.Equal(["Claude", "Fast fixer"], cut.FindAll("#jobProfile option").Select(option => option.TextContent));
		// With no Build order to go by, the job starts on the default provider's own profile.
		Assert.Equal(claudeDefault.Id.ToString(), cut.Find("#jobProfile").GetAttribute("value"));

		cut.Find("#jobProfile").Change(profile.Id.ToString());
		cut.Find("#instances").Change("3");
		EnterRawGoal(cut, "- One\n- Two\n- Three");
		cut.Find("form").Submit();

		Assert.True(submitted);
		Assert.Equal(profile.Id, job.ProfileId);
		Assert.Equal(3, job.RequestedInstances);
	}

	[Fact]
	public void CreateJobModal_PickingAReviewer_NamesItOnTheJob()
	{
		using var context = CreateGoalPromptContext();
		var (claude, openCode) = (NewProvider("Claude", ProviderType.Claude, isDefault: true), NewProvider("OpenCode", ProviderType.OpenCode));
		var claudeDefault = new Profile { Id = Guid.NewGuid(), Name = "Claude", ProviderId = claude.Id, Provider = claude, IsProviderDefault = true };
		// OpenCode can't run read-only, and a reviewer on a provider that is off can't run at all.
		var builder = new Profile { Id = Guid.NewGuid(), Name = "OpenCode builder", ProviderId = openCode.Id, Provider = openCode };
		var grok = new Profile { Id = Guid.NewGuid(), Name = "Grok", InferenceProviderId = Guid.NewGuid(), InferenceProvider = new InferenceProvider { Name = "Grok", IsEnabled = true } };
		var off = new Profile { Id = Guid.NewGuid(), Name = "Switched off", ProviderId = Guid.NewGuid(), Provider = new Provider { Name = "Copilot", Type = ProviderType.Copilot, IsEnabled = false } };
		context.Services.AddSingleton<IProfileService>(new FakeProfileService(claudeDefault, builder, grok, off));
		var job = new Job();
		var cut = context.Render<CreateJobModal>(parameters => parameters
			.Add(component => component.IsVisible, true)
			.Add(component => component.JobModel, job)
			.Add(component => component.Project, new Project { Id = Guid.NewGuid(), Name = "Solo project" })
			.Add(component => component.Branches, new List<GitBranchInfo>())
			.Add(component => component.TemplateLibrary, [])
			.Add(component => component.OnSubmit, EventCallback.Factory.Create(this, () => { })));

		Assert.Equal(["No review", "Claude", "Grok"], cut.FindAll("#jobReviewProfile option").Select(option => option.TextContent));
		Assert.Equal(string.Empty, cut.Find("#jobReviewProfile").GetAttribute("value"));

		cut.Find("#jobReviewProfile").Change(grok.Id.ToString());
		Assert.Contains("follows up anything left undone", cut.Markup);
		EnterRawGoal(cut, "Add a greeting");
		cut.Find("form").Submit();

		Assert.Equal(grok.Id, job.ReviewProfileId);
	}

	[Fact]
	public void CreateJobModal_OnATeamProjectWithAReviewer_LeavesReviewToTheTeamUntilTheJobWorksAlone()
	{
		using var context = CreateGoalPromptContext();
		var claude = NewProvider("Claude", ProviderType.Claude, isDefault: true);
		context.Services.AddSingleton<IProfileService>(new FakeProfileService(
			new Profile { Id = Guid.NewGuid(), Name = "Claude", ProviderId = claude.Id, Provider = claude, IsProviderDefault = true }));
		var job = new Job();
		var cut = context.Render<CreateJobModal>(parameters => parameters
			.Add(component => component.IsVisible, true)
			.Add(component => component.JobModel, job)
			.Add(component => component.Project, new Project { Id = Guid.NewGuid(), Name = "Team project", TeamEnabled = true, ReviewEnabled = true })
			.Add(component => component.Branches, new List<GitBranchInfo>())
			.Add(component => component.TemplateLibrary, [])
			.Add(component => component.OnSubmit, EventCallback.Factory.Create(this, () => { })));

		Assert.Equal("The team's reviewer", cut.Find("#jobReviewProfile option").TextContent);

		cut.Find("#jobWorkAsTeam").Change(false);

		Assert.Equal("No review", cut.Find("#jobReviewProfile option").TextContent);
		Assert.Contains("with no plan and no review", cut.Markup);
		EnterRawGoal(cut, "Fix the flaky test");
		cut.Find("form").Submit();
		Assert.Null(job.ReviewProfileId);
	}

	[Fact]
	public void CreateJobModal_OnAProjectWithAReviewer_NamesItAsTheEmptyChoice()
	{
		using var context = CreateGoalPromptContext();
		var claude = NewProvider("Claude", ProviderType.Claude, isDefault: true);
		var claudeDefault = new Profile { Id = Guid.NewGuid(), Name = "Claude", ProviderId = claude.Id, Provider = claude, IsProviderDefault = true };
		var reviewer = new Profile { Id = Guid.NewGuid(), Name = "Opus reviewer", ProviderId = claude.Id, Provider = claude, ModelId = "opus" };
		context.Services.AddSingleton<IProfileService>(new FakeProfileService(claudeDefault, reviewer));
		var job = new Job();
		var cut = context.Render<CreateJobModal>(parameters => parameters
			.Add(component => component.IsVisible, true)
			.Add(component => component.JobModel, job)
			.Add(component => component.Project, new Project { Id = Guid.NewGuid(), Name = "Reviewed project", DefaultReviewProfileId = reviewer.Id })
			.Add(component => component.Branches, new List<GitBranchInfo>())
			.Add(component => component.TemplateLibrary, [])
			.Add(component => component.OnSubmit, EventCallback.Factory.Create(this, () => { })));

		Assert.Equal("The project's reviewer (Opus reviewer)", cut.Find("#jobReviewProfile option").TextContent);
		Assert.Contains("follows up anything left undone", cut.Markup);

		// The server gives the job the project's reviewer; the form leaves it to do so.
		EnterRawGoal(cut, "Add a greeting");
		cut.Find("form").Submit();
		Assert.Null(job.ReviewProfileId);
	}

	private static Provider NewProvider(string name, ProviderType type, bool isDefault = false)
		=> new() { Id = Guid.NewGuid(), Name = name, Type = type, IsEnabled = true, IsDefault = isDefault };

	[Fact]
	public void CreateJobModal_TicksTheProjectsCredentials_AndSendsAPickOnlyWhenItDiffers()
	{
		using var context = CreateGoalPromptContext();
		var project = new Project { Id = Guid.NewGuid(), Name = "Shop" };
		var forge = new Credential { Id = Guid.NewGuid(), Name = "Laravel Forge", ProjectIds = [project.Id] };
		var dns = new Credential { Id = Guid.NewGuid(), Name = "DNS" };
		var off = new Credential { Id = Guid.NewGuid(), Name = "Old panel", IsEnabled = false, ProjectIds = [project.Id] };
		context.Services.AddSingleton<ICredentialService>(new FakeCredentialService(forge, dns, off));
		var job = new Job { ProjectId = project.Id };
		var cut = context.Render<CreateJobModal>(parameters => parameters
			.Add(component => component.IsVisible, true)
			.Add(component => component.JobModel, job)
			.Add(component => component.Project, project)
			.Add(component => component.Branches, new List<GitBranchInfo>())
			.Add(component => component.TemplateLibrary, [])
			.Add(component => component.OnSubmit, EventCallback.Factory.Create(this, () => { })));

		var forgeBox = $"#job-credential-{forge.Id:N}";
		var dnsBox = $"#job-credential-{dns.Id:N}";
		Assert.True(cut.Find(forgeBox).HasAttribute("checked"));
		Assert.False(cut.Find(dnsBox).HasAttribute("checked"));
		Assert.Empty(cut.FindAll($"#job-credential-{off.Id:N}"));
		Assert.Contains("Laravel Forge · this project's", cut.Markup);

		EnterRawGoal(cut, "Check the deploy log.");
		cut.Find("form").Submit();
		Assert.Null(job.CredentialIds);

		cut.Find(dnsBox).Change(true);
		cut.Find(forgeBox).Change(false);
		cut.Find("form").Submit();
		Assert.Equal([dns.Id], job.CredentialIds!);

		cut.Find(dnsBox).Change(false);
		cut.Find("form").Submit();
		Assert.Equal([], job.CredentialIds!);

		cut.Find(forgeBox).Change(true);
		cut.Find("form").Submit();
		Assert.Null(job.CredentialIds);
	}

	[Fact]
	public void CreateJobModal_OnAProjectWithSeveralRepositories_TicksThemAll_AndSendsAPickOnlyWhenItDiffers()
	{
		using var context = CreateGoalPromptContext();
		var web = new ProjectRepository { Id = Guid.NewGuid(), Name = "web", Path = "/src/web" };
		var project = new Project { Id = Guid.NewGuid(), Name = "Shop", WorkingPath = "/src/api", AdditionalRepositories = [web] };
		var job = new Job { ProjectId = project.Id };
		var cut = context.Render<CreateJobModal>(parameters => parameters
			.Add(component => component.IsVisible, true)
			.Add(component => component.JobModel, job)
			.Add(component => component.Project, project)
			.Add(component => component.Branches, new List<GitBranchInfo>())
			.Add(component => component.TemplateLibrary, [])
			.Add(component => component.OnSubmit, EventCallback.Factory.Create(this, () => { })));

		var apiBox = $"#job-repository-{project.Id:N}";
		var webBox = $"#job-repository-{web.Id:N}";
		Assert.True(cut.Find(apiBox).HasAttribute("checked"));
		Assert.True(cut.Find(webBox).HasAttribute("checked"));
		EnterRawGoal(cut, "Add a menu.");
		cut.Find("form").Submit();
		Assert.Null(job.RepositoryIds);

		cut.Find(apiBox).Change(false);
		cut.Find("form").Submit();
		Assert.Equal([web.Id], job.RepositoryIds!);
		// A job works in at least one.
		Assert.True(cut.Find(webBox).HasAttribute("disabled"));

		cut.Find(apiBox).Change(true);
		cut.Find("form").Submit();
		Assert.Null(job.RepositoryIds);
	}

	[Fact]
	public void CreateJobModal_OnAProjectWithOneRepository_AsksNothingAboutRepositories()
	{
		using var context = CreateGoalPromptContext();
		var cut = context.Render<CreateJobModal>(parameters => parameters
			.Add(component => component.IsVisible, true)
			.Add(component => component.JobModel, new Job())
			.Add(component => component.Project, new Project { Id = Guid.NewGuid(), Name = "Shop", WorkingPath = "/src/api" })
			.Add(component => component.Branches, new List<GitBranchInfo>())
			.Add(component => component.TemplateLibrary, []));

		Assert.Empty(cut.FindAll("[id^=job-repository-]"));
	}

	private sealed class FakeCredentialService(params Credential[] credentials) : ICredentialService
	{
		public Task<List<Credential>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult(credentials.ToList());
		public Task<Credential?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(credentials.FirstOrDefault(credential => credential.Id == id));
		public Task<Credential> CreateAsync(Credential credential, CancellationToken cancellationToken = default) => Task.FromResult(credential);
		public Task<Credential> UpdateAsync(Credential credential, CancellationToken cancellationToken = default) => Task.FromResult(credential);
		public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) => Task.CompletedTask;
	}

	private sealed class FakeProfileService(params Profile[] profiles) : IProfileService
	{
		public Task<IEnumerable<Profile>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<Profile>>(profiles);
		public Task<Profile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(profiles.FirstOrDefault(profile => profile.Id == id));
		public Task<Profile> CreateAsync(Profile created, CancellationToken cancellationToken = default) => Task.FromResult(created);
		public Task<Profile> UpdateAsync(Profile updated, CancellationToken cancellationToken = default) => Task.FromResult(updated);
		public Task SetProviderDefaultAsync(Guid id, CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) => Task.CompletedTask;
	}

	/// <summary>A new job's prompt opens as XML sections; these tests write it as raw text.</summary>
	private static void UseRawText(IRenderedComponent<CreateJobModal> cut)
		=> cut.FindAll("[aria-label='Prompt format'] button").Single(button => button.TextContent == "Raw text").Click();

	private static void EnterRawGoal(IRenderedComponent<CreateJobModal> cut, string prompt)
	{
		UseRawText(cut);
		cut.Find("#goalPrompt").Input(prompt);
	}

	private static BunitContext CreateGoalPromptContext()
	{
		var context = new BunitContext();
		context.JSInterop.SetupModule(ModalDialog.InteropModulePath).Mode = JSRuntimeMode.Loose;
		context.Services.AddSingleton<IProjectService>(new FakeProjectService([]));
		context.Services.AddSingleton<IJobTemplateService>(new FakeJobTemplateService());
		context.Services.AddSingleton<NotificationService>();
		return context;
	}

	private IRenderedComponent<CreateJobModal> RenderGoalPromptModal(BunitContext context, Provider provider, Job job, Action onSubmit)
	{
		return context.Render<CreateJobModal>(parameters => parameters
			.Add(component => component.IsVisible, true)
			.Add(component => component.JobModel, job)
			.Add(component => component.Branches, new List<GitBranchInfo>())
			.Add(component => component.TemplateLibrary, [])
			.Add(component => component.OnSubmit, EventCallback.Factory.Create(this, onSubmit)));
	}

	[Fact]
	public void CreateJobModal_Templates_ChangeTheProfileOnlyWhenTheyNameOne()
	{
		using var context = CreateGoalPromptContext();
		var claude = NewProvider("Claude Code", ProviderType.Claude, isDefault: true);
		var build = new Profile { Id = Guid.NewGuid(), Name = "Claude Code", ProviderId = claude.Id, Provider = claude, IsProviderDefault = true };
		var careful = new Profile { Id = Guid.NewGuid(), Name = "Careful", ProviderId = claude.Id, Provider = claude, ModelId = "opus", ReasoningEffort = "high" };
		context.Services.AddSingleton<IProfileService>(new FakeProfileService(build, careful));
		var leavesItToTheProject = new JobTemplate { Id = Guid.NewGuid(), Name = "Update dependencies", GoalPrompt = "Bring every dependency up to date." };
		var namesAProfile = new JobTemplate { Id = Guid.NewGuid(), Name = "Audit", GoalPrompt = "Audit the auth code.", ProfileId = careful.Id };
		var job = new Job { Branch = "develop", GitChangeDeliveryMode = GitChangeDeliveryMode.PullRequest, TargetBranch = "main" };
		var submitted = false;

		var cut = context.Render<CreateJobModal>(parameters => parameters
			.Add(component => component.IsVisible, true)
			.Add(component => component.JobModel, job)
			.Add(component => component.Branches, new List<GitBranchInfo>())
			.Add(component => component.TemplateLibrary, [leavesItToTheProject, namesAProfile])
			.Add(component => component.OnSubmit, EventCallback.Factory.Create(this, () => submitted = true)));

		// A template that leaves everything to the project keeps its profile, branch and delivery.
		cut.Find("#jobTemplate").Change(leavesItToTheProject.Id.ToString());
		Assert.Equal(build.Id.ToString(), cut.Find("#jobProfile").GetAttribute("value"));

		cut.Find("#jobTemplate").Change(namesAProfile.Id.ToString());
		Assert.Equal(careful.Id.ToString(), cut.Find("#jobProfile").GetAttribute("value"));

		cut.Find("form").Submit();

		Assert.True(submitted);
		Assert.Equal(namesAProfile.Id, job.JobTemplateId);
		Assert.Equal("Audit the auth code.", job.GoalPrompt);
		Assert.Equal(careful.Id, job.ProfileId);
		Assert.Equal("develop", job.Branch);
		Assert.Equal(GitChangeDeliveryMode.PullRequest, job.GitChangeDeliveryMode);
		Assert.Equal("main", job.TargetBranch);
	}

	private sealed class FakeJobTemplateService : IJobTemplateService
	{
		public Task<IEnumerable<JobTemplate>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<JobTemplate>>([]);
		public Task<JobTemplate?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult<JobTemplate?>(null);
		public Task<JobTemplate> CreateAsync(JobTemplate template, CancellationToken cancellationToken = default) => Task.FromResult(template);
		public Task<JobTemplate> UpdateAsync(JobTemplate template, CancellationToken cancellationToken = default) => Task.FromResult(template);
		public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task<JobTemplate> IncrementUseCountAsync(Guid id, CancellationToken cancellationToken = default)
			=> Task.FromResult(new JobTemplate { Id = id, Name = "Template", GoalPrompt = "Prompt" });
		public Task<IReadOnlyList<VibeSwarm.Shared.Models.JobTemplateProjectRun>> GetRunsAsync(Guid templateId, CancellationToken cancellationToken = default)
			=> Task.FromResult<IReadOnlyList<VibeSwarm.Shared.Models.JobTemplateProjectRun>>([]);
		public Task<VibeSwarm.Shared.Models.JobTemplateRunResult> RunAsync(Guid templateId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken = default)
			=> Task.FromResult(new VibeSwarm.Shared.Models.JobTemplateRunResult());
	}

	private sealed class FakeProjectService(IReadOnlyList<Project> projects, Project? detailedProject = null) : FakeProjectServiceBase
	{
		public override Task<IEnumerable<Project>> GetAllAsync(CancellationToken cancellationToken = default)
			=> Task.FromResult<IEnumerable<Project>>(projects);

		public override Task<IEnumerable<Project>> GetRecentAsync(int count, CancellationToken cancellationToken = default)
			=> Task.FromResult<IEnumerable<Project>>([]);

		public override Task<Project?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
			=> Task.FromResult(detailedProject?.Id == id ? detailedProject : projects.FirstOrDefault(project => project.Id == id));

		public override Task<Project?> GetByIdWithJobsAsync(Guid id, CancellationToken cancellationToken = default)
			=> Task.FromResult<Project?>(null);

		public override Task<IEnumerable<ProjectWithStats>> GetAllWithStatsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<ProjectWithStats>>([]);
		public override Task<IEnumerable<DashboardProjectInfo>> GetRecentWithLatestJobAsync(int count, CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<DashboardProjectInfo>>([]);
		public override Task<DashboardJobMetrics> GetDashboardJobMetricsAsync(int rangeDays, CancellationToken cancellationToken = default) => Task.FromResult(new DashboardJobMetrics { RangeDays = rangeDays, Buckets = [] });
		public override Task<IEnumerable<DashboardRunningJobInfo>> GetDashboardRunningJobsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<DashboardRunningJobInfo>>([]);
	}

}
