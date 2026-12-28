using Bunit;
using VibeSwarm.Client.Components.Common.Primitives;
using VibeSwarm.Client.Components.Jobs;
using VibeSwarm.Shared.Data;

namespace VibeSwarm.Tests;

public sealed class StatusPrimitivesTests
{
	[Theory]
	[InlineData(JobStatus.Completed, "bi-check-lg", "theme-success")]
	[InlineData(JobStatus.Failed, "bi-x-lg", "theme-danger")]
	[InlineData(JobStatus.Paused, "bi-chat-dots-fill", "theme-warning")]
	[InlineData(JobStatus.New, "bi-hourglass-split", "vs-status-hollow")]
	[InlineData(JobStatus.Cancelled, "bi-slash-lg", "vs-status-hollow")]
	public void JobStatusIcon_IsOneMarkWhoseFillSaysHowItWent(JobStatus status, string glyph, string look)
	{
		using var context = new BunitContext();

		var mark = Assert.Single(context.Render<JobStatusIcon>(parameters => parameters.Add(icon => icon.Status, status)).FindAll("*"));

		Assert.Contains("vs-status", mark.ClassList);
		Assert.Contains(glyph, mark.ClassList);
		Assert.Contains(look, mark.ClassList);
		Assert.False(string.IsNullOrEmpty(mark.GetAttribute("title")));
	}

	[Fact]
	public void JobStatusIcon_SpinsOnlyWhileTheJobRuns()
	{
		using var context = new BunitContext();

		foreach (var status in Enum.GetValues<JobStatus>())
		{
			var running = status is JobStatus.Started or JobStatus.Planning or JobStatus.Processing;
			var icon = context.Render<JobStatusIcon>(parameters => parameters.Add(component => component.Status, status));
			Assert.Equal(running ? 1 : 0, icon.FindAll(".spinner-border").Count);
		}
	}

	[Fact]
	public void ProjectMark_KeepsAProjectsColourWhateverTheCaseOfItsName()
	{
		using var context = new BunitContext();
		string Classes(string name) => context.Render<ProjectMark>(parameters => parameters.Add(mark => mark.Name, name)).Find("span").ClassName!;

		// Fixed values: string.GetHashCode is seeded per process and would repaint every project on restart.
		Assert.Equal(Classes("VibeSwarm"), Classes(" vibeswarm "));
		var colours = new[] { "Aurora Storefront", "Ledger API", "Field Notes", "Pixel Forge", "Homelab", "VibeSwarm" }.Select(Classes).Distinct().Count();
		Assert.True(colours >= 4, $"Six projects share {colours} colours.");
	}

	[Fact]
	public void SectionHeader_ShowsItsCountBesideTheTitleOnlyWhenGivenOne()
	{
		using var context = new BunitContext();

		var counted = context.Render<SectionHeader>(parameters => parameters.Add(header => header.Title, "Running").Add(header => header.Count, 2));
		Assert.Equal("Running", counted.Find("h2").TextContent);
		Assert.Equal("2", counted.Find(".badge").TextContent);

		Assert.Empty(context.Render<SectionHeader>(parameters => parameters.Add(header => header.Title, "Recent")).FindAll(".badge"));
	}
}
