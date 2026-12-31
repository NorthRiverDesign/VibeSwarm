using System.Runtime.CompilerServices;
using VibeSwarm.Web.Safety;

namespace VibeSwarm.Tests;

internal static class TestDataRoot
{
	/// <summary>Keeps sandbox homes and worktrees of test projects out of the real data folder.</summary>
	[ModuleInitializer]
	internal static void Initialize()
	{
		CheckoutSafety.DataRoot = Path.Combine(Path.GetTempPath(), $"vibeswarm-test-data-{Environment.ProcessId}");
		AppDomain.CurrentDomain.ProcessExit += (_, _) =>
		{
			try
			{
				Directory.Delete(CheckoutSafety.DataRoot, recursive: true);
			}
			catch (IOException)
			{
			}
			catch (UnauthorizedAccessException)
			{
			}
		};
	}
}
