using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using VibeSwarm.Client.Components.Projects;
using VibeSwarm.Client.Models;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Tests;

public sealed class ProjectSafetyUiTests : IDisposable
{
	private readonly BunitContext _context = new();
	private readonly StubSafetyService _safety = new();

	public ProjectSafetyUiTests()
	{
		_context.JSInterop.Mode = JSRuntimeMode.Loose;
		_context.Services.AddSingleton<IProjectSafetyService>(_safety);
	}

	public void Dispose() => _context.Dispose();

	[Fact]
	public void TrustDialog_TrustsWhatIsSelected_AndProtectsTheRest()
	{
		var mine = new Project { Id = Guid.NewGuid(), Name = "Mine", WorkingPath = "/src/mine" };
		var theirs = new Project { Id = Guid.NewGuid(), Name = "Theirs", WorkingPath = "/src/theirs" };
		var saved = false;
		var dialog = _context.Render<ProjectTrustModal>(parameters => parameters
			.Add(p => p.IsVisible, true).Add(p => p.Projects, [theirs, mine]).Add(p => p.OnSaved, () => saved = true));

		Assert.Contains(dialog.FindAll("button"), button => button.TextContent.Trim() == "Protect all");
		dialog.FindAll("#project-trust-list input")[0].Change(true);
		dialog.FindAll("button").Single(button => button.TextContent.Trim() == "Trust 1, protect 1").Click();

		dialog.WaitForAssertion(() => Assert.True(saved));
		Assert.Equal([new ProjectTrustChoice(mine.Id, true), new ProjectTrustChoice(theirs.Id, false)], _safety.Choices);
	}

	[Fact]
	public void SafetyDialog_ShowsAFindingAsPlainText_AndAllowsOnlyThatOne()
	{
		_safety.Status = new ProjectSafetyStatus
		{
			CanReview = true,
			Report = new ProjectSafetyReport
			{
				ScannedAtUtc = DateTime.UtcNow.AddMinutes(-5),
				FilesScanned = 120,
				Findings =
				[
					new() { Severity = SafetySeverity.Warning, Rule = "build-task", Title = "Runs code in the build", File = "a.targets", Line = 3, Fingerprint = "warn" },
					new() { Severity = SafetySeverity.Danger, Rule = "hidden-code", Title = "Code hidden after 400 spaces", File = "postcss.config.js", Line = 1, Excerpt = "<img src=x onerror=steal()>", Fingerprint = "bad" }
				]
			}
		};
		var dialog = _context.Render<ProjectSafetyModal>(parameters => parameters.Add(p => p.IsVisible, true).Add(p => p.ProjectId, Guid.NewGuid()).Add(p => p.ProjectName, "Borrowed"));

		dialog.WaitForAssertion(() => Assert.Contains("Jobs wait until you have looked at this", dialog.Markup));
		Assert.Empty(dialog.FindAll("img"));
		Assert.Contains("<img src=x onerror=steal()>", dialog.Find("pre").TextContent);
		dialog.FindAll("button").Single(button => button.TextContent.Contains("allow it")).Click();

		dialog.WaitForAssertion(() => Assert.Contains("Nothing holds jobs back", dialog.Markup));
		Assert.Equal(["bad"], _safety.Status.Report.AllowedFingerprints);
	}

	[Fact]
	public void ListItem_SaysWhenSuspiciousCodeHoldsAProjectsJobs()
	{
		var project = new Project { Id = Guid.NewGuid(), Name = "Borrowed", SafetyBlocked = true };
		Assert.Contains("Held: suspicious code", Render(project));

		project.Trust = ProjectTrust.Trusted;
		Assert.DoesNotContain("Held: suspicious code", Render(project));

		string Render(Project shown) => _context.Render<ProjectListItem>(parameters => parameters.Add(p => p.Project, shown).Add(p => p.Stats, new ProjectJobStats())).Markup;
	}

	[Theory]
	[InlineData(ProjectTrust.Undecided, false, ProjectTrust.Protected)]
	[InlineData(ProjectTrust.Trusted, true, ProjectTrust.Trusted)]
	public void ProjectForm_CarriesTheChoice(ProjectTrust stored, bool shown, ProjectTrust saved)
	{
		var form = ProjectModalFormModel.FromProject(new Project { Name = "P", WorkingPath = "/src/p", Trust = stored });

		Assert.Equal(shown, form.IsOwnCode);
		Assert.Equal(saved, form.ToProject().Trust);
	}

	private sealed class StubSafetyService : IProjectSafetyService
	{
		public ProjectSafetyStatus Status { get; set; } = new();
		public List<ProjectTrustChoice> Choices { get; } = [];

		public Task<ProjectSafetyStatus?> GetStatusAsync(Guid projectId, CancellationToken cancellationToken = default) => Task.FromResult<ProjectSafetyStatus?>(Status);
		public Task<ProjectSafetyStatus?> ScanAsync(Guid projectId, CancellationToken cancellationToken = default) => Task.FromResult<ProjectSafetyStatus?>(Status);
		public Task<ProjectSafetyStatus?> ReviewAsync(Guid projectId, CancellationToken cancellationToken = default) => Task.FromResult<ProjectSafetyStatus?>(Status);

		public Task<ProjectSafetyStatus?> AllowAsync(Guid projectId, IReadOnlyCollection<string> fingerprints, CancellationToken cancellationToken = default)
		{
			Status.Report!.AllowedFingerprints.AddRange(fingerprints);
			return Task.FromResult<ProjectSafetyStatus?>(Status);
		}

		public Task SetTrustAsync(IReadOnlyCollection<ProjectTrustChoice> choices, CancellationToken cancellationToken = default)
		{
			Choices.AddRange(choices);
			return Task.CompletedTask;
		}
	}
}
