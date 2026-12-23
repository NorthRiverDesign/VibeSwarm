using VibeSwarm.Web.Services;

namespace VibeSwarm.Tests;

public sealed class CappedConsoleOutputTests
{
	[Fact]
	public void KeepsEveryLine_BelowTheCap()
	{
		var output = new CappedConsoleOutput(maxLength: 1_000);

		output.AppendLine("first");
		output.AppendLine("second");

		Assert.Equal($"first{Environment.NewLine}second{Environment.NewLine}", output.ToString());
	}

	[Fact]
	public void MarksTheCutOnce_HoweverManyLinesFollow()
	{
		var output = new CappedConsoleOutput(maxLength: 10);

		output.AppendLine("0123456789");
		for (var index = 0; index < 500; index++)
		{
			output.AppendLine($"dropped {index}");
		}

		var text = output.ToString();
		Assert.StartsWith("0123456789", text);
		Assert.DoesNotContain("dropped", text);
		Assert.Equal(1, text.Split(CappedConsoleOutput.TruncationMarker).Length - 1);
	}
}
