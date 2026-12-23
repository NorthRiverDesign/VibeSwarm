using System.Diagnostics;
using VibeSwarm.Shared.Utilities;

namespace VibeSwarm.Tests;

/// <summary>
/// Cancelling a job ends in <see cref="PlatformHelper.TryKillProcessTree"/>. It used to run
/// "kill -TERM -&lt;pid&gt;", a process-group kill, but Process.Start leaves a CLI in the
/// service's group, so nothing was signalled (procps 4 even exits 0) and a cancelled Claude job
/// kept editing the checkout for ten minutes. These start processes the way providers do.
/// </summary>
public sealed class PlatformHelperKillTests : IDisposable
{
	private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(10);
	private readonly List<Process> _started = [];
	private readonly List<int> _strays = [];

	public void Dispose()
	{
		foreach (var process in _started)
		{
			try
			{
				if (!process.HasExited)
				{
					process.Kill(entireProcessTree: true);
				}
			}
			catch (InvalidOperationException)
			{
			}

			process.Dispose();
		}

		foreach (var processId in _strays)
		{
			try
			{
				Process.GetProcessById(processId).Kill();
			}
			catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
			{
			}
		}
	}

	[Fact]
	public void TryKillProcessTree_StopsAProcessOutsideAnyGroupOfItsOwn_AndItsChildren()
	{
		if (!OperatingSystem.IsLinux())
		{
			return;
		}

		var root = StartShell("sleep 300 & sleep 300 & wait");
		var tree = WaitForTree(root.Id, expectedCount: 3);

		// The case the old group kill missed: the CLI shares the test runner's process group.
		Assert.NotEqual(root.Id, tree[0].ProcessGroupId);

		Assert.True(PlatformHelper.TryKillProcessTree(root.Id, gracePeriod: TimeSpan.FromSeconds(2)));

		Assert.True(root.HasExited);
		Assert.All(tree, process => AssertGone(process));
	}

	[Fact]
	public void TryKillProcessTree_KillsWhatIgnoresTheRequestToStop()
	{
		if (!OperatingSystem.IsLinux())
		{
			return;
		}

		// An ignored signal stays ignored across fork and exec, so the child sleep ignores TERM too.
		var root = StartShell("trap '' TERM; sleep 300 & wait");
		var tree = WaitForTree(root.Id, expectedCount: 2);
		var stopwatch = Stopwatch.StartNew();

		Assert.True(PlatformHelper.TryKillProcessTree(root.Id, gracePeriod: TimeSpan.FromMilliseconds(500)));

		Assert.True(root.HasExited);
		Assert.All(tree, process => AssertGone(process));
		Assert.True(stopwatch.Elapsed >= TimeSpan.FromMilliseconds(400), "SIGKILL came before the grace period ran out");
	}

	[Fact]
	public void TryKillProcessTree_ReachesAGroupMemberWhoseParentAlreadyExited()
	{
		if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/setsid") && !File.Exists("/bin/setsid"))
		{
			return;
		}

		// A group leader (a shell running a background command) whose member was orphaned: the
		// member's parent subshell is gone, so only the group still connects it to the job.
		var root = StartShell("setsid sh -c '(sleep 301 &); exec sleep 300' & wait");
		var tree = WaitForTree(root.Id, expectedCount: 2);
		var leader = tree.First(p => p.ParentProcessId == root.Id);
		var orphan = WaitFor(
			() =>
			{
				var inTree = PlatformHelper.SnapshotProcessTree(root.Id).Select(p => p.ProcessId).ToHashSet();
				return FindGroupMembers(leader.ProcessId).FirstOrDefault(p => !inTree.Contains(p.ProcessId));
			},
			"the orphaned group member");
		_strays.Add(orphan.ProcessId);
		Assert.DoesNotContain(PlatformHelper.SnapshotProcessTree(root.Id), p => p.ProcessId == orphan.ProcessId);

		Assert.True(PlatformHelper.TryKillProcessTree(root.Id, gracePeriod: TimeSpan.FromSeconds(2)));

		AssertGone(leader);
		AssertGone(orphan);
	}

	[Fact]
	public void TryKillProcessTree_ReportsAProcessThatIsAlreadyGone()
	{
		if (!OperatingSystem.IsLinux())
		{
			return;
		}

		var root = StartShell("exit 0");
		root.WaitForExit();

		Assert.True(PlatformHelper.TryKillProcessTree(root.Id));
	}

	[Fact]
	public void TryKillProcessTree_NeverTargetsTheServiceItself()
	{
		Assert.False(PlatformHelper.TryKillProcessTree(Environment.ProcessId));
		Assert.False(PlatformHelper.TryKillProcessTree(1));
		Assert.False(PlatformHelper.TryKillProcessTree(0));
	}

	[Theory]
	[InlineData("a) b (c")]
	[InlineData("claude")]
	public void ParseProcessStat_CountsFieldsFromTheLastParenthesis(string name)
	{
		var stat = $"4242 ({name}) S 17 4242 4242 0 -1 4194560 120 0 0 0 3 1 40 200 20 0 7 0 987654 12345 678 18446744073709551615 1 1 0 0 0 0 0 4096 0 0 0 0 17 2 0 0 0 0 0";

		var parsed = PlatformHelper.ParseProcessStat(stat);

		Assert.NotNull(parsed);
		Assert.Equal(4242, parsed.Value.ProcessId);
		Assert.Equal(17, parsed.Value.ParentProcessId);
		Assert.Equal(4242, parsed.Value.ProcessGroupId);
		Assert.Equal('S', parsed.Value.State);
		Assert.Equal(987654UL, parsed.Value.StartTime);
		Assert.Equal(name, parsed.Value.Name);
		Assert.Equal(244, parsed.Value.CpuTicks);
		Assert.Equal(678, parsed.Value.ResidentPages);
	}

	[Theory]
	[InlineData("")]
	[InlineData("4242 (truncated) S 17")]
	[InlineData("no parentheses here")]
	public void ParseProcessStat_RejectsWhatItCannotRead(string stat)
	{
		Assert.Null(PlatformHelper.ParseProcessStat(stat));
	}

	private Process StartShell(string script)
	{
		var startInfo = new ProcessStartInfo("/bin/sh")
		{
			UseShellExecute = false,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
		};
		startInfo.ArgumentList.Add("-c");
		startInfo.ArgumentList.Add(script);

		var process = Process.Start(startInfo)!;
		_started.Add(process);
		return process;
	}

	private static List<PlatformHelper.UnixProcessStat> WaitForTree(int rootProcessId, int expectedCount) =>
		WaitFor(() =>
		{
			var tree = PlatformHelper.SnapshotProcessTree(rootProcessId);
			return tree.Count >= expectedCount ? tree : null;
		}, $"{expectedCount} processes under {rootProcessId}");

	private static T WaitFor<T>(Func<T?> probe, string what)
	{
		var deadline = DateTime.UtcNow + StartTimeout;
		while (true)
		{
			var value = probe();
			if (value is not null && !EqualityComparer<T>.Default.Equals(value, default))
			{
				return value;
			}

			if (DateTime.UtcNow >= deadline)
			{
				throw new TimeoutException($"Timed out waiting for {what}.");
			}

			Thread.Sleep(20);
		}
	}

	private static List<PlatformHelper.UnixProcessStat> FindGroupMembers(int processGroupId) =>
		Directory.EnumerateDirectories("/proc")
			.Select(Path.GetFileName)
			.Where(name => name != null && name.All(char.IsAsciiDigit))
			.Select(name => PlatformHelper.ReadProcessStat(int.Parse(name!)))
			.Where(stat => stat is { } s && s.ProcessGroupId == processGroupId && s.State is not ('Z' or 'X'))
			.Select(stat => stat!.Value)
			.ToList();

	/// <summary>Gone, a zombie, or a new process on a reused PID. Allows a moment for reaping.</summary>
	private static void AssertGone(PlatformHelper.UnixProcessStat process)
	{
		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
		while (true)
		{
			var current = PlatformHelper.ReadProcessStat(process.ProcessId);
			if (current is not { } stat || stat.StartTime != process.StartTime || stat.State is 'Z' or 'X')
			{
				return;
			}

			Assert.True(DateTime.UtcNow < deadline, $"Process {process.ProcessId} is still running");
			Thread.Sleep(20);
		}
	}
}
