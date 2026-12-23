using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Utilities;
using VibeSwarm.Web.Services;

namespace VibeSwarm.Tests;

public sealed class SystemMetricsServiceTests
{
	private const long Megabyte = 1 << 20;
	private static readonly Guid ProjectId = Guid.NewGuid();
	private static readonly Guid JobId = Guid.NewGuid();

	private readonly FakeTimeProvider _time = new();
	private readonly FakeHostProbe _probe = new();
	private readonly Dictionary<Guid, Guid> _running = new() { [JobId] = ProjectId };

	private SystemMetricsService CreateService() => new(_probe, () => _running, _time) { FirstInterval = TimeSpan.Zero };

	/// <summary>Takes the first readings, then moves on five seconds and 1000 ticks of host CPU time.</summary>
	private async Task<SystemMetrics> MeasureAsync(SystemMetricsService service, Action change)
	{
		await service.GetAsync();
		_time.Advance(TimeSpan.FromSeconds(5));
		_probe.Host = _probe.Host! with { CpuTotalTicks = _probe.Host.CpuTotalTicks + 1000, CpuIdleTicks = _probe.Host.CpuIdleTicks + 400 };
		change();
		return await service.GetAsync();
	}

	[Fact]
	public async Task GetAsync_MeasuresTheHost()
	{
		var metrics = await MeasureAsync(CreateService(), () => { });

		Assert.True(metrics.IsSupported);
		Assert.Equal(60, metrics.CpuPercent);
		Assert.Equal(3000 * Megabyte, metrics.MemoryUsedBytes);
		Assert.Equal(8000 * Megabyte, metrics.MemoryTotalBytes);
		Assert.Empty(metrics.Jobs);
	}

	[Fact]
	public async Task GetAsync_IsUnsupported_WithoutHostCounters()
	{
		_probe.Host = null;

		Assert.False((await CreateService().GetAsync()).IsSupported);
	}

	[Fact]
	public async Task GetAsync_AddsUpAJobsProcessTree_AndWhatTheTreeLeftBehind()
	{
		_probe.Processes = [Process(1, 0, 9000), Process(10, 1, 100), Process(11, 10, 50), Process(20, 1, 500), Process(30, 1, 70)];
		// 11 is the CLI's child, 20 a build server whose own parent has exited, 30 somebody else's.
		_probe.Tags = new() { [10] = JobId, [20] = JobId };

		var metrics = await MeasureAsync(CreateService(), () =>
			_probe.Processes = [Process(1, 0, 9900), Process(10, 1, 110), Process(11, 10, 90), Process(20, 1, 700), Process(30, 1, 400)]);

		var job = Assert.Single(metrics.Jobs);
		Assert.Equal((JobId, ProjectId), (job.JobId, job.ProjectId));
		Assert.Equal(25, job.CpuPercent);
		Assert.Equal(3 * 10 * Megabyte, job.MemoryBytes);
		Assert.DoesNotContain(11, _probe.TagReads);
	}

	[Fact]
	public async Task GetAsync_CountsAChildsTimeOnce_WhenItExits()
	{
		_probe.Processes = [Process(10, 1, 100), Process(11, 10, 300)];
		_probe.Tags = new() { [10] = JobId };

		// 11 ran 20 ticks more before it exited, all of which its parent took over; so did 30
		// ticks of commands that started and ended between the samples.
		var metrics = await MeasureAsync(CreateService(), () => _probe.Processes = [Process(10, 1, 450)]);

		Assert.Equal(5, Assert.Single(metrics.Jobs).CpuPercent);
	}

	[Fact]
	public async Task GetAsync_KeepsTheRestOfTheJob_WhenALeftBehindProcessExits()
	{
		_probe.Processes = [Process(10, 1, 100), Process(20, 1, 5000)];
		_probe.Tags = new() { [10] = JobId, [20] = JobId };

		var metrics = await MeasureAsync(CreateService(), () => _probe.Processes = [Process(10, 1, 200)]);

		Assert.Equal(10, Assert.Single(metrics.Jobs).CpuPercent);
	}

	[Fact]
	public async Task GetAsync_TreatsAReusedProcessIdAsANewProcess()
	{
		_probe.Processes = [Process(10, 1, 100), Process(11, 10, 800)];
		_probe.Tags = new() { [10] = JobId };

		var metrics = await MeasureAsync(CreateService(), () =>
			_probe.Processes = [Process(10, 1, 900), Process(11, 10, 40, startTime: 77)]);

		Assert.Equal(4, Assert.Single(metrics.Jobs).CpuPercent);
	}

	[Fact]
	public async Task GetAsync_ReadsTheTagAgain_OnceALaunchedProcessBecomesTheCli()
	{
		_probe.Processes = [Process(10, 1, 0, name: ".NET TP Worker")];

		var metrics = await MeasureAsync(CreateService(), () =>
		{
			_probe.Processes = [Process(10, 1, 10, name: "claude")];
			_probe.Tags = new() { [10] = JobId };
		});

		Assert.Equal(1, Assert.Single(metrics.Jobs).CpuPercent);
	}

	[Fact]
	public async Task GetAsync_LeavesOutJobsThatAreNotRunning()
	{
		_probe.Processes = [Process(10, 1, 100)];
		_probe.Tags = new() { [10] = Guid.NewGuid() };

		Assert.Empty((await MeasureAsync(CreateService(), () => { })).Jobs);
	}

	[Fact]
	public async Task GetAsync_ReportsTrafficPerSecond_CountingASharedConnectionOnce()
	{
		_probe.Processes = [Process(10, 1, 100), Process(11, 10, 0), Process(30, 1, 0)];
		_probe.Tags = new() { [10] = JobId };
		_probe.Sockets = [new("a b", [10, 11], 1000, 5000), new("c d", [30], 0, 0)];

		var metrics = await MeasureAsync(CreateService(), () =>
			_probe.Sockets = [new("a b", [10, 11], 1500, 15000), new("c d", [30], 9999, 9999), new("e f", [11], 100, 200)]);

		var job = Assert.Single(metrics.Jobs);
		Assert.Equal(2040, job.ReceivedBytesPerSecond);
		Assert.Equal(120, job.SentBytesPerSecond);
	}

	[Fact]
	public async Task GetAsync_LeavesTrafficOut_WhenConnectionsCannotBeRead()
	{
		_probe.Processes = [Process(10, 1, 100)];
		_probe.Tags = new() { [10] = JobId };
		_probe.Sockets = null;

		var job = Assert.Single((await MeasureAsync(CreateService(), () => { })).Jobs);

		Assert.Null(job.ReceivedBytesPerSecond);
		Assert.Null(job.SentBytesPerSecond);
		Assert.Equal(0, job.CpuPercent);
	}

	[Fact]
	public async Task GetAsync_SharesOneReading_BetweenRequestsCloseTogether()
	{
		var service = CreateService();
		var first = await service.GetAsync();
		var reads = _probe.HostReads;

		_time.Advance(TimeSpan.FromSeconds(1));
		Assert.Same(first, await service.GetAsync());
		Assert.Equal(reads, _probe.HostReads);

		// After a long gap the old sample would average over it, so a pair is taken again.
		_time.Advance(TimeSpan.FromMinutes(10));
		Assert.NotSame(first, await service.GetAsync());
		Assert.Equal(reads + 2, _probe.HostReads);
	}

	[Fact]
	public void ProjectUsage_AddsUpItsJobs_AndIsNullWithoutAny()
	{
		var metrics = new SystemMetrics
		{
			Jobs =
			[
				new JobResourceUsage { ProjectId = ProjectId, CpuPercent = 10, MemoryBytes = 5, SentBytesPerSecond = 1, ReceivedBytesPerSecond = 2 },
				new JobResourceUsage { ProjectId = ProjectId, CpuPercent = 15, MemoryBytes = 6 },
				new JobResourceUsage { ProjectId = Guid.NewGuid(), CpuPercent = 50, MemoryBytes = 100 }
			]
		};

		var project = metrics.GetProjectUsage(ProjectId)!;

		Assert.Equal((25d, 11L, 1d, 2d), (project.CpuPercent, project.MemoryBytes, project.SentBytesPerSecond, project.ReceivedBytesPerSecond));
		Assert.Null(metrics.GetProjectUsage(Guid.NewGuid()));
	}

	[Fact]
	public void ParseHost_CountsIoWaitAsIdle_AndGuestTimeOnce()
	{
		var host = LinuxHostProbe.ParseHost(
			"cpu  100 20 30 800 40 5 5 0 60 7\ncpu0 1 2 3 4 5 6 7 8 9 10\n",
			"MemTotal:        8251584 kB\nMemFree:         2012368 kB\nMemAvailable:    5378048 kB\n");

		Assert.Equal(new HostReading(1000, 840, 8251584L * 1024, 5378048L * 1024), host);
		Assert.Null(LinuxHostProbe.ParseHost("", ""));
	}

	[Fact]
	public void ParseSockets_ReadsOwnedConnectionsToOtherMachines()
	{
		var sockets = LinuxHostProbe.ParseSockets("""
			ESTAB      0      0      192.0.2.10:56040 198.51.100.7:443   users:(("claude",pid=183498,fd=23))          cubic wscale:13,10 bytes_sent:209898 bytes_acked:209899 bytes_received:9023 segs_out:180
			ESTAB      0      292    [2001:db8::1]:5000    [2001:db8::2]:52522 users:(("npm exec @x",pid=5,fd=3),("node",pid=6,fd=3),("node",pid=6,fd=4)) cubic bytes_received:12
			ESTAB      0      0          127.0.0.1:3306      127.0.0.1:39816 users:(("node",pid=7,fd=1)) cubic bytes_sent:5 bytes_received:5
			ESTAB      0      0      [::ffff:127.0.0.1]:80   [::ffff:127.0.0.1]:81 users:(("node",pid=7,fd=1)) cubic bytes_sent:5
			ESTAB      0      0      192.0.2.10:80   192.0.2.10:81 users:(("node",pid=7,fd=1)) cubic bytes_sent:5
			ESTAB      0      0      192.0.2.10:34464 203.0.113.4:27018                                              cubic bytes_sent:902 bytes_received:782007

			""");

		Assert.Collection(sockets,
			socket =>
			{
				Assert.Equal([183498], socket.ProcessIds);
				Assert.Equal((209898L, 9023L), (socket.SentBytes, socket.ReceivedBytes));
			},
			socket =>
			{
				Assert.Equal([5, 6], socket.ProcessIds);
				Assert.Equal((0L, 12L), (socket.SentBytes, socket.ReceivedBytes));
			});
	}

	[Fact]
	public void JobProcessTag_ReadsOnlyItsOwnVariable()
	{
		Assert.Equal(JobId, JobProcessTag.Parse(Encoding.ASCII.GetBytes($"PATH=/bin\0VIBESWARM_JOB_ID={JobId}\0HOME=/\0")));
		Assert.Null(JobProcessTag.Parse(Encoding.ASCII.GetBytes($"PATH=/bin\0MY_VIBESWARM_JOB_ID={JobId}\0")));
		Assert.Null(JobProcessTag.Parse("VIBESWARM_JOB_ID=nonsense"u8));
		Assert.Null(JobProcessTag.Parse([]));
	}

	[Fact]
	public void JobProcessTag_KeepsTheRunsVariables()
	{
		var variables = new Dictionary<string, string> { ["APP_URL"] = "https://example.com" };

		var tagged = JobProcessTag.AddTo(variables, JobId);

		Assert.Equal("https://example.com", tagged["APP_URL"]);
		Assert.Equal(JobId.ToString(), tagged[JobProcessTag.VariableName]);
		Assert.Single(variables);
	}

	/// <summary>The real probe against a real tagged process and a child that outlived its parent.</summary>
	[Fact]
	public async Task LinuxHostProbe_FindsATaggedProcess_AndTheOneItLeftBehind()
	{
		if (!OperatingSystem.IsLinux())
		{
			return;
		}

		var startInfo = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true };
		startInfo.ArgumentList.Add("-c");
		// The subshell exits at once, so its sleep is handed to another parent.
		startInfo.ArgumentList.Add("(sleep 300 >/dev/null & echo $!); exec sleep 300 >/dev/null");
		startInfo.Environment[JobProcessTag.VariableName] = JobId.ToString();
		using var process = System.Diagnostics.Process.Start(startInfo)!;
		var orphanId = int.Parse((await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)))!);
		try
		{
			var probe = new LinuxHostProbe();
			Assert.Equal(JobId, probe.ReadJobTag(orphanId));

			var service = new SystemMetricsService(probe, () => _running, TimeProvider.System) { FirstInterval = TimeSpan.FromMilliseconds(100) };
			var metrics = await service.GetAsync();

			Assert.True(metrics.IsSupported);
			Assert.InRange(metrics.CpuPercent!.Value, 0, 100);
			Assert.InRange(metrics.MemoryUsedBytes, 1, metrics.MemoryTotalBytes);
			var orphan = PlatformHelper.ReadProcessStat(orphanId)!.Value;
			Assert.NotEqual(process.Id, orphan.ParentProcessId);
			Assert.True(Assert.Single(metrics.Jobs).MemoryBytes > probe.ReadMemoryBytes(orphan));
		}
		finally
		{
			process.Kill();
			System.Diagnostics.Process.GetProcessById(orphanId).Kill();
		}
	}

	private static PlatformHelper.UnixProcessStat Process(int id, int parentId, long cpuTicks, ulong startTime = 5, string name = "node")
		=> new(id, parentId, id, 'S', startTime) { Name = name, CpuTicks = cpuTicks, ResidentPages = 1 };

	private sealed class FakeHostProbe : IHostProbe
	{
		public HostReading? Host { get; set; } = new(10_000, 9_000, 8000 * Megabyte, 5000 * Megabyte);
		public int HostReads { get; private set; }
		public List<PlatformHelper.UnixProcessStat> Processes { get; set; } = [];
		public Dictionary<int, Guid> Tags { get; set; } = [];
		public List<int> TagReads { get; } = [];
		public List<SocketReading>? Sockets { get; set; } = [];

		public HostReading? ReadHost()
		{
			HostReads++;
			return Host;
		}

		public IReadOnlyList<PlatformHelper.UnixProcessStat> ReadProcesses() => Processes;

		public Guid? ReadJobTag(int processId)
		{
			TagReads.Add(processId);
			return Tags.TryGetValue(processId, out var jobId) ? jobId : null;
		}

		public long ReadMemoryBytes(PlatformHelper.UnixProcessStat process) => 10 * Megabyte;

		public Task<IReadOnlyList<SocketReading>?> ReadSocketsAsync(CancellationToken cancellationToken)
			=> Task.FromResult<IReadOnlyList<SocketReading>?>(Sockets);
	}
}
