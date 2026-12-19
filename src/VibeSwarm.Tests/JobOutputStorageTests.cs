using VibeSwarm.Shared.Services;

namespace VibeSwarm.Tests;

public sealed class JobOutputStorageTests
{
	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("Done.\n<commit-summary>Fix it</commit-summary>")]
	public void TrimForStorage_LeavesOutputWithinTheCapAlone(string? output)
	{
		Assert.Equal(output, JobOutputStorage.TrimForStorage(output));
	}

	[Fact]
	public void TrimForStorage_KeepsWholeLinesFromTheEnd()
	{
		var line = new string('a', 999);
		var output = string.Join('\n', Enumerable.Repeat(line, 1500).Append("last line"));

		var trimmed = JobOutputStorage.TrimForStorage(output)!;

		Assert.True(trimmed.Length <= JobOutputStorage.MaxOutputLength);
		Assert.StartsWith(line + "\n", trimmed);
		Assert.EndsWith("\nlast line", trimmed);
	}

	[Fact]
	public void TrimForStorage_KeepsTheTailOfOneHugeLine()
	{
		var output = new string('a', JobOutputStorage.MaxOutputLength) + "the end";

		var trimmed = JobOutputStorage.TrimForStorage(output)!;

		Assert.Equal(JobOutputStorage.MaxOutputLength, trimmed.Length);
		Assert.EndsWith("the end", trimmed);
	}
}
