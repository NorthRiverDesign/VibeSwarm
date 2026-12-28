using Bunit;
using VibeSwarm.Client.Components.Jobs;
using VibeSwarm.Shared.Data;

namespace VibeSwarm.Tests;

public sealed class JobChangeSetsCardTests
{
	[Fact]
	public void ChangeSet_ShowsSavedWorkAndTheFilesItChanged()
	{
		using var context = new BunitContext();
		var saved = new JobChangeSet
		{
			Id = Guid.NewGuid(),
			FollowUpIndex = 0,
			WorkSnapshotCommit = "fedcba9876543210",
			GitDiff = """
				=== Committed changes since abc1234 ===
				diff --git a/src/App.cs b/src/App.cs
				--- a/src/App.cs
				+++ b/src/App.cs
				@@ -1,2 +1,2 @@
				-old
				+new

				=== Uncommitted changes ===
				diff --git a/src/App.cs b/src/App.cs
				--- a/src/App.cs
				+++ b/src/App.cs
				@@ -1 +1,2 @@
				 new
				+more
				"""
		};
		var delivered = new JobChangeSet { Id = Guid.NewGuid(), FollowUpIndex = 1, GitCommitHash = "abc1234567" };

		var cut = context.Render<JobChangeSetsCard>(parameters => parameters
			.Add(component => component.ChangeSets, new List<JobChangeSet> { saved, delivered }));

		var rows = cut.FindAll("button[aria-expanded]");
		Assert.Equal(2, rows.Count);

		rows[1].Click();
		Assert.Contains("abc1234", cut.Markup);
		Assert.DoesNotContain("Saved, so later runs", cut.Markup);
		Assert.Empty(cut.FindAll("li"));

		cut.FindAll("button[aria-expanded]")[0].Click();
		Assert.Contains("Saved, so later runs", cut.Markup);

		var file = Assert.Single(cut.FindAll("li"));
		Assert.Contains("src/App.cs", file.TextContent);
		Assert.Contains("+2", file.TextContent);
		Assert.Contains("1", file.QuerySelector(".fg-danger")!.TextContent);
	}
}
