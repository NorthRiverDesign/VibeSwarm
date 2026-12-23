using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using VibeSwarm.Shared.Utilities;

namespace VibeSwarm.Web.Services;

/// <summary>The host's CPU time so far, in clock ticks across all cores, and its memory now.</summary>
internal sealed record HostReading(long CpuTotalTicks, long CpuIdleTicks, long MemoryTotalBytes, long MemoryAvailableBytes);

/// <summary>What one TCP connection has carried so far, and the processes holding it.</summary>
internal sealed record SocketReading(string Connection, IReadOnlyList<int> ProcessIds, long SentBytes, long ReceivedBytes);

/// <summary>Raw counters from the host; <see cref="SystemMetricsService"/> turns them into usage.</summary>
internal interface IHostProbe
{
	/// <summary>Null when this host can't be measured.</summary>
	HostReading? ReadHost();

	IReadOnlyList<PlatformHelper.UnixProcessStat> ReadProcesses();

	/// <summary>The job a process is tagged with; null when it has no tag or belongs to another user.</summary>
	Guid? ReadJobTag(int processId);

	long ReadMemoryBytes(PlatformHelper.UnixProcessStat process);

	/// <summary>Open connections to other machines, or null when they can't be read.</summary>
	Task<IReadOnlyList<SocketReading>?> ReadSocketsAsync(CancellationToken cancellationToken);
}

/// <summary>Reads /proc, and asks <c>ss</c> (iproute2) for traffic, which /proc doesn't split by process.</summary>
internal sealed partial class LinuxHostProbe : IHostProbe
{
	private static readonly TimeSpan SocketTimeout = TimeSpan.FromSeconds(5);

	public HostReading? ReadHost()
	{
		try
		{
			return OperatingSystem.IsLinux() ? ParseHost(File.ReadAllText("/proc/stat"), File.ReadAllText("/proc/meminfo")) : null;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	public IReadOnlyList<PlatformHelper.UnixProcessStat> ReadProcesses() => PlatformHelper.ReadProcessStats();

	public Guid? ReadJobTag(int processId)
	{
		try
		{
			return JobProcessTag.Parse(File.ReadAllBytes($"/proc/{processId}/environ"));
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	/// <summary>
	/// Memory shared with other processes counts in part (PSS), so a total doesn't count a
	/// browser's or a runtime's shared pages once per process.
	/// </summary>
	public long ReadMemoryBytes(PlatformHelper.UnixProcessStat process)
	{
		try
		{
			if (FindKilobytes(File.ReadAllText($"/proc/{process.ProcessId}/smaps_rollup"), "Pss:") is long proportional)
			{
				return proportional;
			}
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
		}

		return process.ResidentPages * Environment.SystemPageSize;
	}

	public async Task<IReadOnlyList<SocketReading>?> ReadSocketsAsync(CancellationToken cancellationToken)
	{
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(SocketTimeout);
		using var process = new Process
		{
			StartInfo = new ProcessStartInfo("ss", "-tinpHO")
			{
				UseShellExecute = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true
			}
		};

		try
		{
			process.Start();
			var error = process.StandardError.ReadToEndAsync(timeout.Token);
			var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
			await error;
			await process.WaitForExitAsync(timeout.Token);
			return process.ExitCode == 0 ? ParseSockets(output) : null;
		}
		catch (System.ComponentModel.Win32Exception)
		{
			// Not installed
			return null;
		}
		catch (OperationCanceledException)
		{
			PlatformHelper.TryKillProcessTree(process.Id);
			cancellationToken.ThrowIfCancellationRequested();
			return null;
		}
	}

	internal static HostReading? ParseHost(string stat, string memoryInfo)
	{
		// "cpu  user nice system idle iowait irq softirq steal guest guest_nice"; guest time is
		// already in user and nice.
		var fields = stat.Split('\n', 2)[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
		if (fields.Length < 5 || fields[0] != "cpu"
			|| FindKilobytes(memoryInfo, "MemTotal:") is not long memoryTotal
			|| FindKilobytes(memoryInfo, "MemAvailable:") is not long memoryAvailable)
		{
			return null;
		}

		var ticks = fields.Skip(1).Take(8)
			.Select(field => long.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0)
			.ToList();
		return new HostReading(ticks.Sum(), ticks[3] + ticks.ElementAtOrDefault(4), memoryTotal, memoryAvailable);
	}

	/// <summary>
	/// Parses <c>ss -tinpHO</c>: state, two queues, local and peer address, then the owners and the
	/// connection's counters. Connections within this machine are left out.
	/// </summary>
	internal static List<SocketReading> ParseSockets(string output)
	{
		var sockets = new List<SocketReading>();
		foreach (var line in output.Split('\n'))
		{
			var fields = line.Split(' ', 6, StringSplitOptions.RemoveEmptyEntries);
			if (fields.Length < 6 || IsLocal(fields[3], fields[4]))
			{
				continue;
			}

			var processIds = OwnerPattern().Matches(fields[5])
				.Select(match => int.Parse(match.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture))
				.Distinct()
				.ToList();
			if (processIds.Count > 0)
			{
				sockets.Add(new SocketReading($"{fields[3]} {fields[4]}", processIds,
					ReadCounter(SentPattern(), fields[5]), ReadCounter(ReceivedPattern(), fields[5])));
			}
		}

		return sockets;
	}

	/// <summary>Loopback, or this machine talking to its own address.</summary>
	private static bool IsLocal(string local, string peer)
	{
		var peerHost = GetHost(peer);
		return peerHost == GetHost(local) || (IPAddress.TryParse(peerHost, out var address) && IPAddress.IsLoopback(address));
	}

	private static string GetHost(string endpoint)
	{
		var colon = endpoint.LastIndexOf(':');
		return (colon < 0 ? endpoint : endpoint[..colon]).Trim('[', ']');
	}

	/// <summary>ss leaves a counter out while it is zero.</summary>
	private static long ReadCounter(Regex pattern, string details)
		=> pattern.Match(details) is { Success: true } match
			&& long.TryParse(match.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0;

	private static long? FindKilobytes(string text, string name)
	{
		foreach (var line in text.AsSpan().EnumerateLines())
		{
			if (line.StartsWith(name, StringComparison.Ordinal))
			{
				var value = line[name.Length..].Trim();
				var unit = value.IndexOf(' ');
				return long.TryParse(unit < 0 ? value : value[..unit], NumberStyles.None, CultureInfo.InvariantCulture, out var kilobytes)
					? kilobytes * 1024
					: null;
			}
		}

		return null;
	}

	[GeneratedRegex(@",pid=(\d+),fd=")]
	private static partial Regex OwnerPattern();

	[GeneratedRegex(@"\bbytes_sent:(\d+)")]
	private static partial Regex SentPattern();

	[GeneratedRegex(@"\bbytes_received:(\d+)")]
	private static partial Regex ReceivedPattern();
}
