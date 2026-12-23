using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.Utilities;

namespace VibeSwarm.Web.Services;

/// <summary>
/// Turns the host's counters into usage by comparing two samples. It samples only when asked, so
/// it costs nothing while nobody has the dashboard open.
/// </summary>
public sealed class SystemMetricsService : ISystemMetricsService
{
	/// <summary>Requests closer together than this share one answer; a shorter window reads as noise.</summary>
	private static readonly TimeSpan MinimumInterval = TimeSpan.FromSeconds(2);

	/// <summary>An older sample would average over time nobody was watching, so a new one is taken first.</summary>
	private static readonly TimeSpan MaximumInterval = TimeSpan.FromSeconds(30);

	private readonly IHostProbe _probe;
	private readonly Func<IReadOnlyDictionary<Guid, Guid>> _getRunningJobProjects;
	private readonly TimeProvider _time;
	private readonly SemaphoreSlim _lock = new(1, 1);
	private Dictionary<ProcessKey, Guid?> _jobTags = [];
	private Sample? _previous;
	private SystemMetrics? _latest;

	public SystemMetricsService(JobProcessingService jobs)
		: this(new LinuxHostProbe(), jobs.GetRunningJobProjects, TimeProvider.System)
	{
	}

	internal SystemMetricsService(IHostProbe probe, Func<IReadOnlyDictionary<Guid, Guid>> getRunningJobProjects, TimeProvider time)
	{
		_probe = probe;
		_getRunningJobProjects = getRunningJobProjects;
		_time = time;
	}

	/// <summary>How long the first of a pair of samples waits for the second; for tests.</summary>
	internal TimeSpan FirstInterval { get; init; } = TimeSpan.FromSeconds(1);

	/// <summary>One process for its whole life: a reused PID has another start time.</summary>
	private readonly record struct ProcessId(int Id, ulong StartTime);

	/// <summary>
	/// One program in one process. A CLI being launched still has VibeSwarm's environment for a
	/// moment; the name changes with the environment, so its tag is read again.
	/// </summary>
	private readonly record struct ProcessKey(ProcessId Process, string Name);

	private sealed record ProcessSample(int ParentId, long CpuTicks, Guid? JobId);

	private sealed record Sample(
		long Timestamp,
		HostReading Host,
		Dictionary<ProcessId, ProcessSample> Processes,
		Dictionary<Guid, long> JobMemory,
		Dictionary<string, (Guid JobId, long Sent, long Received)>? Sockets);

	public async Task<SystemMetrics> GetAsync(CancellationToken cancellationToken = default)
	{
		await _lock.WaitAsync(cancellationToken);
		try
		{
			var age = _previous == null ? TimeSpan.MaxValue : _time.GetElapsedTime(_previous.Timestamp);
			if (_latest != null && age < MinimumInterval)
			{
				return _latest;
			}

			if (_previous == null || age > MaximumInterval)
			{
				_latest = null;
				_previous = await TakeSampleAsync(_getRunningJobProjects(), cancellationToken);
				if (_previous == null)
				{
					return new SystemMetrics();
				}

				await Task.Delay(FirstInterval, _time, cancellationToken);
			}

			var running = _getRunningJobProjects();
			if (await TakeSampleAsync(running, cancellationToken) is not { } current)
			{
				return new SystemMetrics();
			}

			_latest = Compare(_previous, current, running);
			_previous = current;
			return _latest;
		}
		finally
		{
			_lock.Release();
		}
	}

	private async Task<Sample?> TakeSampleAsync(IReadOnlyDictionary<Guid, Guid> runningJobs, CancellationToken cancellationToken)
	{
		if (_probe.ReadHost() is not { } host)
		{
			return null;
		}

		var timestamp = _time.GetTimestamp();
		var stats = _probe.ReadProcesses();
		var jobsByProcess = AssignToJobs(stats, runningJobs);
		var processes = new Dictionary<ProcessId, ProcessSample>(stats.Count);
		var memory = new Dictionary<Guid, long>();
		foreach (var stat in stats)
		{
			var jobId = jobsByProcess.GetValueOrDefault(stat.ProcessId);
			processes[new ProcessId(stat.ProcessId, stat.StartTime)] = new ProcessSample(stat.ParentProcessId, stat.CpuTicks, jobId);
			if (jobId is Guid id)
			{
				memory[id] = memory.GetValueOrDefault(id) + _probe.ReadMemoryBytes(stat);
			}
		}

		return new Sample(timestamp, host, processes, memory, await ReadJobSocketsAsync(jobsByProcess, memory.Count > 0, cancellationToken));
	}

	/// <summary>
	/// A process belongs to its parent's job. One whose parent has none belongs to the job in its
	/// own tag, as long as that job is still running.
	/// </summary>
	private Dictionary<int, Guid?> AssignToJobs(IReadOnlyList<PlatformHelper.UnixProcessStat> stats, IReadOnlyDictionary<Guid, Guid> runningJobs)
	{
		var assigned = new Dictionary<int, Guid?>(stats.Count);
		var tags = new Dictionary<ProcessKey, Guid?>();
		if (runningJobs.Count > 0)
		{
			var byId = stats.ToDictionary(stat => stat.ProcessId);
			foreach (var stat in stats)
			{
				Assign(stat, byId);
			}
		}

		_jobTags = tags;
		return assigned;

		Guid? Assign(PlatformHelper.UnixProcessStat stat, Dictionary<int, PlatformHelper.UnixProcessStat> byId)
		{
			if (assigned.TryGetValue(stat.ProcessId, out var known))
			{
				return known;
			}

			// Set before looking up: a PID reused mid-read could make the parents a circle.
			assigned[stat.ProcessId] = null;
			var jobId = byId.TryGetValue(stat.ParentProcessId, out var parent) ? Assign(parent, byId) : null;
			if (jobId == null && ReadTag(stat) is Guid tagged && runningJobs.ContainsKey(tagged))
			{
				jobId = tagged;
			}

			assigned[stat.ProcessId] = jobId;
			return jobId;
		}

		Guid? ReadTag(PlatformHelper.UnixProcessStat stat)
		{
			// Kernel threads use no memory and have no environment.
			if (stat.ResidentPages == 0)
			{
				return null;
			}

			var key = new ProcessKey(new ProcessId(stat.ProcessId, stat.StartTime), stat.Name);
			return tags[key] = _jobTags.TryGetValue(key, out var known) ? known : _probe.ReadJobTag(stat.ProcessId);
		}
	}

	private async Task<Dictionary<string, (Guid JobId, long Sent, long Received)>?> ReadJobSocketsAsync(
		Dictionary<int, Guid?> jobsByProcess, bool hasJobProcesses, CancellationToken cancellationToken)
	{
		var jobSockets = new Dictionary<string, (Guid JobId, long Sent, long Received)>();
		if (!hasJobProcesses)
		{
			return jobSockets;
		}

		if (await _probe.ReadSocketsAsync(cancellationToken) is not { } sockets)
		{
			return null;
		}

		foreach (var socket in sockets)
		{
			// Forked processes can hold one connection between them; it counts once.
			if (socket.ProcessIds.Select(id => jobsByProcess.GetValueOrDefault(id)).FirstOrDefault(id => id != null) is Guid jobId)
			{
				jobSockets[socket.Connection] = (jobId, socket.SentBytes, socket.ReceivedBytes);
			}
		}

		return jobSockets;
	}

	private SystemMetrics Compare(Sample previous, Sample current, IReadOnlyDictionary<Guid, Guid> runningJobs)
	{
		// Process times and the host's come in the same ticks, so their ratio needs no clock rate.
		var hostTicks = current.Host.CpuTotalTicks - previous.Host.CpuTotalTicks;
		var idleTicks = current.Host.CpuIdleTicks - previous.Host.CpuIdleTicks;
		var seconds = _time.GetElapsedTime(previous.Timestamp, current.Timestamp).TotalSeconds;
		var ticksByJob = CompareCpu(previous, current);

		return new SystemMetrics
		{
			IsSupported = true,
			CpuPercent = ToPercent(hostTicks - idleTicks),
			MemoryUsedBytes = current.Host.MemoryTotalBytes - current.Host.MemoryAvailableBytes,
			MemoryTotalBytes = current.Host.MemoryTotalBytes,
			Jobs = current.JobMemory
				.Where(job => runningJobs.ContainsKey(job.Key))
				.Select(job =>
				{
					var traffic = CompareTraffic(previous, current, job.Key);
					return new JobResourceUsage
					{
						JobId = job.Key,
						ProjectId = runningJobs[job.Key],
						CpuPercent = ToPercent(ticksByJob.GetValueOrDefault(job.Key)),
						MemoryBytes = job.Value,
						ReceivedBytesPerSecond = ToRate(traffic?.Received),
						SentBytesPerSecond = ToRate(traffic?.Sent)
					};
				})
				.ToList()
		};

		double? ToPercent(long ticks) => hostTicks > 0 ? Math.Clamp(100.0 * ticks / hostTicks, 0, 100) : null;

		double? ToRate(long? bytes) => seconds > 0 ? bytes / seconds : null;
	}

	/// <summary>
	/// CPU time each job used between two samples. A process's ticks include the children it has
	/// waited for, so commands that came and went in between are counted by their parent. A child
	/// that exits moves its ticks there, and what the earlier sample already counted comes off.
	/// </summary>
	private static Dictionary<Guid, long> CompareCpu(Sample previous, Sample current)
	{
		var ticks = new Dictionary<Guid, long>();
		foreach (var (process, sample) in current.Processes)
		{
			if (sample.JobId is Guid jobId)
			{
				var before = previous.Processes.TryGetValue(process, out var earlier) ? earlier.CpuTicks : 0;
				ticks[jobId] = ticks.GetValueOrDefault(jobId) + sample.CpuTicks - before;
			}
		}

		var parentJobs = previous.Processes.ToLookup(process => process.Key.Id, process => process.Value.JobId);
		foreach (var (process, sample) in previous.Processes)
		{
			if (sample.JobId is Guid jobId && !current.Processes.ContainsKey(process) && parentJobs[sample.ParentId].Contains(jobId))
			{
				ticks[jobId] = ticks.GetValueOrDefault(jobId) - sample.CpuTicks;
			}
		}

		return ticks;
	}

	private static (long Sent, long Received)? CompareTraffic(Sample previous, Sample current, Guid jobId)
	{
		if (previous.Sockets == null || current.Sockets == null)
		{
			return null;
		}

		var sent = 0L;
		var received = 0L;
		foreach (var (connection, socket) in current.Sockets.Where(socket => socket.Value.JobId == jobId))
		{
			// Lower than before means the same ports carry a new connection.
			var before = previous.Sockets.GetValueOrDefault(connection);
			var isSame = before.Sent <= socket.Sent && before.Received <= socket.Received;
			sent += socket.Sent - (isSame ? before.Sent : 0);
			received += socket.Received - (isSame ? before.Received : 0);
		}

		return (sent, received);
	}
}
