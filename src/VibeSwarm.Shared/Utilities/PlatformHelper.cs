using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VibeSwarm.Shared.Utilities;

public static class PlatformHelper
{
	public static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
	public static bool IsLinux => RuntimeInformation.IsOSPlatform(OSPlatform.Linux);
	public static bool IsMacOS => RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
	public static string OsDescription => RuntimeInformation.OSDescription;
	public static string ShellExecutable => IsWindows ? "cmd.exe" : "/bin/sh";
	public static string ShellArgumentPrefix => IsWindows ? "/c" : "-c";

	public static string ResolveExecutablePath(string executableName, string? customPath = null, string? searchPath = null)
	{
		// If custom path is provided and exists, use it
		if (!string.IsNullOrEmpty(customPath))
		{
			if (File.Exists(customPath))
				return customPath;

			// On Windows, try adding .exe if not present
			if (IsWindows && !customPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
			{
				var withExe = customPath + ".exe";
				if (File.Exists(withExe))
					return withExe;
			}
		}

		// Try to find in PATH
		var pathDirs = (searchPath ?? Environment.GetEnvironmentVariable("PATH"))?.Split(Path.PathSeparator) ?? Array.Empty<string>();

		foreach (var dir in pathDirs)
		{
			try
			{
				var fullPath = Path.Combine(dir, executableName);

				if (IsWindows)
				{
					// On Windows, try with common extensions
					var extensions = new[] { ".exe", ".cmd", ".bat", "" };
					foreach (var ext in extensions)
					{
						var pathWithExt = fullPath + ext;
						if (File.Exists(pathWithExt))
							return pathWithExt;
					}
				}
				else
				{
					// On Unix, check if file exists and is executable
					if (File.Exists(fullPath))
						return fullPath;
				}
			}
			catch
			{
				// Ignore path errors (invalid characters, etc.)
			}
		}

		// Return original name and let the system resolve it
		return executableName;
	}

	public static string GetEnhancedPath(string? homeDir = null)
	{
		var currentPath = Environment.GetEnvironmentVariable("PATH") ?? "";

		if (IsWindows)
		{
			return currentPath;
		}

		// Try to determine home directory if not provided
		if (string.IsNullOrEmpty(homeDir))
		{
			homeDir = Environment.GetEnvironmentVariable("HOME");
		}

		var additionalPaths = new List<string>();

		// Always add system paths that might be missing in systemd services
		additionalPaths.AddRange(new[]
		{
			"/usr/local/bin",
			"/usr/local/sbin",
			"/usr/bin",
			"/usr/sbin",
			"/bin",
			"/sbin",
			"/snap/bin",  // Ubuntu snap packages
			"/opt/homebrew/bin",  // macOS ARM homebrew
			"/opt/homebrew/sbin"
		});

		if (!string.IsNullOrEmpty(homeDir))
		{
			// User-specific paths where CLI tools are commonly installed
			additionalPaths.AddRange(new[]
			{
				Path.Combine(homeDir, ".local", "bin"),  // pip, pipx, many tools
				Path.Combine(homeDir, "bin"),
				Path.Combine(homeDir, ".cargo", "bin"),  // Rust/Cargo tools
				Path.Combine(homeDir, "go", "bin"),  // Go tools
				Path.Combine(homeDir, ".npm-global", "bin"),  // npm global (custom prefix)
				Path.Combine(homeDir, ".npm-packages", "bin"),  // npm global (another common location)
			});

			// nvm (Node Version Manager) - check for installed versions
			var nvmDir = Path.Combine(homeDir, ".nvm", "versions", "node");
			if (Directory.Exists(nvmDir))
			{
				try
				{
					// Add the most recent node version's bin directory
					var nodeVersions = Directory.GetDirectories(nvmDir)
						.OrderByDescending(d => d)
						.Take(3);  // Add the 3 most recent versions

					foreach (var versionDir in nodeVersions)
					{
						additionalPaths.Add(Path.Combine(versionDir, "bin"));
					}
				}
				catch
				{
					// Ignore errors scanning nvm directory
				}
			}

			// fnm (Fast Node Manager) - similar to nvm
			var fnmDir = Path.Combine(homeDir, ".local", "share", "fnm", "node-versions");
			if (Directory.Exists(fnmDir))
			{
				try
				{
					var nodeVersions = Directory.GetDirectories(fnmDir)
						.OrderByDescending(d => d)
						.Take(3);

					foreach (var versionDir in nodeVersions)
					{
						additionalPaths.Add(Path.Combine(versionDir, "installation", "bin"));
					}
				}
				catch
				{
					// Ignore errors scanning fnm directory
				}
			}

			// volta (Node version manager)
			var voltaBin = Path.Combine(homeDir, ".volta", "bin");
			if (Directory.Exists(voltaBin))
			{
				additionalPaths.Add(voltaBin);
			}

			// pyenv
			var pyenvShims = Path.Combine(homeDir, ".pyenv", "shims");
			if (Directory.Exists(pyenvShims))
			{
				additionalPaths.Add(pyenvShims);
			}

			// rbenv (Ruby)
			var rbenvShims = Path.Combine(homeDir, ".rbenv", "shims");
			if (Directory.Exists(rbenvShims))
			{
				additionalPaths.Add(rbenvShims);
			}

			// Deno
			var denoBin = Path.Combine(homeDir, ".deno", "bin");
			if (Directory.Exists(denoBin))
			{
				additionalPaths.Add(denoBin);
			}

			// Bun
			var bunBin = Path.Combine(homeDir, ".bun", "bin");
			if (Directory.Exists(bunBin))
			{
				additionalPaths.Add(bunBin);
			}
		}

		// Filter to only existing paths not already in PATH
		var newPaths = additionalPaths
			.Where(p => Directory.Exists(p) && !currentPath.Contains(p))
			.Distinct();

		if (newPaths.Any())
		{
			return string.Join(Path.PathSeparator.ToString(),
				newPaths.Concat(new[] { currentPath }));
		}

		return currentPath;
	}

	/// <summary>
	/// Where a command that isn't about any project runs. Not VibeSwarm's own folder: that can lie
	/// in a project's checkout, whose files coding CLIs and git obey.
	/// </summary>
	public static string NeutralDirectory
	{
		get
		{
			var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			return home.Length > 0 ? home : Path.GetTempPath();
		}
	}

	public static void ConfigureForCrossPlatform(ProcessStartInfo startInfo, string? homeDir = null, string? pathOverride = null)
	{
		if (string.IsNullOrEmpty(startInfo.WorkingDirectory))
		{
			startInfo.WorkingDirectory = NeutralDirectory;
		}

		startInfo.UseShellExecute = false;
		startInfo.CreateNoWindow = true;
		startInfo.RedirectStandardOutput = true;
		startInfo.RedirectStandardError = true;
		startInfo.RedirectStandardInput = true;

		// On Linux/macOS, ensure we have comprehensive PATH for CLI tools
		if (!IsWindows)
		{
			startInfo.Environment["PATH"] = pathOverride ?? GetEnhancedPath(homeDir);

			// Also ensure HOME is set (may be missing in systemd services)
			if (!string.IsNullOrEmpty(homeDir) && string.IsNullOrEmpty(startInfo.Environment["HOME"]))
			{
				startInfo.Environment["HOME"] = homeDir;
			}
		}
	}

	/// <summary>
	/// Stops a process and everything it started. On Unix it asks first (SIGTERM, so a CLI can save
	/// its session and stop its own children), waits <paramref name="gracePeriod"/> (default 3s),
	/// then SIGKILLs what is left. Returns true once the process has exited.
	/// </summary>
	public static bool TryKillProcessTree(int processId, Action<string>? logger = null, TimeSpan? gracePeriod = null)
	{
		if (processId <= 1 || processId == Environment.ProcessId)
		{
			return false;
		}

		try
		{
			var process = Process.GetProcessById(processId);

			if (IsWindows)
			{
				// On Windows, use taskkill to kill the entire process tree
				try
				{
					var killInfo = new ProcessStartInfo
					{
						FileName = "taskkill",
						Arguments = $"/F /T /PID {processId}",
						UseShellExecute = false,
						CreateNoWindow = true,
						RedirectStandardOutput = true,
						RedirectStandardError = true
					};

					using var killProcess = Process.Start(killInfo);
					killProcess?.WaitForExit(5000);

					logger?.Invoke($"Executed taskkill for process {processId}");
				}
				catch (Exception ex)
				{
					logger?.Invoke($"taskkill failed: {ex.Message}, falling back to Kill()");
					// Fall back to direct kill
					process.Kill(entireProcessTree: true);
				}
			}
			else
			{
				KillUnixProcessTree(process, gracePeriod ?? DefaultKillGracePeriod, logger);
			}

			// Wait a bit and verify the process is gone
			try
			{
				process.WaitForExit(3000);
				return process.HasExited;
			}
			catch
			{
				return true; // Process probably gone
			}
		}
		catch (ArgumentException)
		{
			// Process not found - already terminated
			logger?.Invoke($"Process {processId} already terminated");
			return true;
		}
		catch (Exception ex)
		{
			logger?.Invoke($"Failed to kill process {processId}: {ex.Message}");
			return false;
		}
	}

	private static bool IsBubblewrap(int processId)
	{
		try
		{
			return File.ReadAllText($"/proc/{processId}/comm").Trim() == "bwrap";
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return false;
		}
	}

	private static readonly TimeSpan DefaultKillGracePeriod = TimeSpan.FromSeconds(3);

	/// <summary>
	/// Unix half of <see cref="TryKillProcessTree"/>. Process.Start doesn't give a child a process
	/// group of its own: a CLI shares the service's group, so "kill -TERM -&lt;pid&gt;" reaches nobody
	/// (and procps 4 still exits 0 without "--"). The tree is read from /proc instead and every
	/// member signalled by PID. A descendant leading its own group (a shell running a background
	/// command) has that group signalled too, which reaches members whose parent already exited.
	/// Without /proc (macOS) only the process is asked, and .NET's tree kill does the rest.
	/// </summary>
	private static void KillUnixProcessTree(Process process, TimeSpan gracePeriod, Action<string>? logger)
	{
		var tree = SnapshotProcessTree(process.Id);
		var ownGroup = ReadProcessStat(Environment.ProcessId)?.ProcessGroupId;
		var groups = tree
			.Where(p => p.ProcessGroupId == p.ProcessId && p.ProcessGroupId > 1 && p.ProcessGroupId != ownGroup)
			.Select(p => p.ProcessGroupId)
			.ToList();
		var processIds = tree.Count > 0 ? tree.Select(p => p.ProcessId).ToList() : [process.Id];

		// A sandbox (bwrap) that is asked to stop takes everything in it down at once. It ends by
		// itself when the CLI inside has, so only the CLI and its children are asked.
		var inSandbox = processIds.Where(id => !IsBubblewrap(id)).ToList();
		SendSignal("TERM", inSandbox.Count > 0 ? inSandbox : processIds, groups);
		logger?.Invoke($"Sent SIGTERM to process {process.Id} and {processIds.Count - 1} descendant(s)");

		var deadline = DateTime.UtcNow + gracePeriod;
		while (DateTime.UtcNow < deadline && (!process.HasExited || tree.Any(IsStillRunning)))
		{
			Thread.Sleep(100);
		}

		var survivors = tree.Where(IsStillRunning).Select(p => p.ProcessId).ToList();
		if (survivors.Count > 0 || groups.Count > 0)
		{
			SendSignal("KILL", survivors, groups);
		}

		if (!process.HasExited)
		{
			process.Kill(entireProcessTree: true);
		}

		if (survivors.Count > 0)
		{
			logger?.Invoke($"Sent SIGKILL to {survivors.Count} process(es) left after {gracePeriod.TotalSeconds:0.#}s");
		}
	}

	/// <summary>Signals PIDs and process groups with one POSIX kill: "kill -s TERM -- 123 -456".</summary>
	private static void SendSignal(string signal, IReadOnlyCollection<int> processIds, IReadOnlyCollection<int> processGroupIds)
	{
		if (processIds.Count == 0 && processGroupIds.Count == 0)
		{
			return;
		}

		var startInfo = new ProcessStartInfo(File.Exists("/bin/kill") ? "/bin/kill" : "kill")
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
		};
		startInfo.ArgumentList.Add("-s");
		startInfo.ArgumentList.Add(signal);
		startInfo.ArgumentList.Add("--");
		foreach (var processId in processIds)
		{
			startInfo.ArgumentList.Add(processId.ToString(System.Globalization.CultureInfo.InvariantCulture));
		}
		foreach (var processGroupId in processGroupIds)
		{
			startInfo.ArgumentList.Add((-processGroupId).ToString(System.Globalization.CultureInfo.InvariantCulture));
		}

		try
		{
			using var kill = Process.Start(startInfo);
			if (kill == null)
			{
				return;
			}

			// Some targets may be gone already; kill reports them and signals the rest.
			kill.StandardOutput.ReadToEnd();
			kill.StandardError.ReadToEnd();
			kill.WaitForExit(2000);
		}
		catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
		{
		}
	}

	public readonly record struct UnixProcessStat(int ProcessId, int ParentProcessId, int ProcessGroupId, char State, ulong StartTime)
	{
		/// <summary>The command name; it changes when the process runs another program.</summary>
		public string Name { get; init; } = string.Empty;

		/// <summary>CPU time in clock ticks, with that of the children it has waited for.</summary>
		public long CpuTicks { get; init; }

		/// <summary>Memory pages in RAM, those shared with other processes included.</summary>
		public long ResidentPages { get; init; }
	}

	/// <summary>The process and all its descendants, read from /proc; empty without /proc.</summary>
	internal static List<UnixProcessStat> SnapshotProcessTree(int rootProcessId)
	{
		if (ReadProcessStat(rootProcessId) is not { } root)
		{
			return [];
		}

		var childrenByParent = new Dictionary<int, List<UnixProcessStat>>();
		foreach (var stat in ReadProcessStats())
		{
			if (!childrenByParent.TryGetValue(stat.ParentProcessId, out var siblings))
			{
				childrenByParent[stat.ParentProcessId] = siblings = [];
			}
			siblings.Add(stat);
		}

		var tree = new List<UnixProcessStat> { root };
		var seen = new HashSet<int> { root.ProcessId };
		for (var i = 0; i < tree.Count; i++)
		{
			if (!childrenByParent.TryGetValue(tree[i].ProcessId, out var children))
			{
				continue;
			}

			foreach (var child in children)
			{
				if (seen.Add(child.ProcessId))
				{
					tree.Add(child);
				}
			}
		}

		return tree;
	}

	/// <summary>Every process on the host, read from /proc; empty without /proc.</summary>
	public static List<UnixProcessStat> ReadProcessStats()
	{
		var stats = new List<UnixProcessStat>();
		try
		{
			foreach (var entry in Directory.EnumerateDirectories("/proc"))
			{
				if (int.TryParse(Path.GetFileName(entry), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var processId)
					&& ReadProcessStat(processId) is { } stat)
				{
					stats.Add(stat);
				}
			}
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
		}

		return stats;
	}

	internal static UnixProcessStat? ReadProcessStat(int processId)
	{
		try
		{
			return ParseProcessStat(File.ReadAllText($"/proc/{processId}/stat"));
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	/// <summary>
	/// Parses /proc/&lt;pid&gt;/stat. The command name sits in parentheses and may itself hold spaces
	/// and parentheses, so fields are counted from the last ')'.
	/// </summary>
	internal static UnixProcessStat? ParseProcessStat(string stat)
	{
		var open = stat.IndexOf('(');
		var close = stat.LastIndexOf(')');
		if (open <= 0 || close < open || close + 2 > stat.Length)
		{
			return null;
		}

		// After the name: state(3) ppid(4) pgrp(5) ... starttime(22), so starttime is index 19.
		var fields = stat[(close + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
		var invariant = System.Globalization.CultureInfo.InvariantCulture;
		if (fields.Length < 20
			|| fields[0].Length != 1
			|| !int.TryParse(stat.AsSpan(0, open).Trim(), System.Globalization.NumberStyles.None, invariant, out var processId)
			|| !int.TryParse(fields[1], System.Globalization.NumberStyles.None, invariant, out var parentProcessId)
			|| !int.TryParse(fields[2], System.Globalization.NumberStyles.None, invariant, out var processGroupId)
			|| !ulong.TryParse(fields[19], System.Globalization.NumberStyles.None, invariant, out var startTime))
		{
			return null;
		}

		// utime(14) stime(15) cutime(16) cstime(17) ... rss(24)
		var cpuTicks = 0L;
		foreach (var field in fields.AsSpan(11, 4))
		{
			cpuTicks += long.TryParse(field, System.Globalization.NumberStyles.AllowLeadingSign, invariant, out var ticks) ? ticks : 0;
		}
		var residentPages = fields.Length > 21 && long.TryParse(fields[21], System.Globalization.NumberStyles.None, invariant, out var pages) ? pages : 0;

		return new UnixProcessStat(processId, parentProcessId, processGroupId, fields[0][0], startTime)
		{
			Name = stat[(open + 1)..close],
			CpuTicks = cpuTicks,
			ResidentPages = residentPages
		};
	}

	/// <summary>Running and still the same process: a reused PID has another start time; a zombie has exited.</summary>
	private static bool IsStillRunning(UnixProcessStat snapshot) =>
		ReadProcessStat(snapshot.ProcessId) is { } current
			&& current.StartTime == snapshot.StartTime
			&& current.State is not ('Z' or 'X');

	public static string EscapeArgument(string argument)
	{
		if (string.IsNullOrEmpty(argument))
			return "\"\"";

		if (IsWindows)
		{
			// Windows escaping rules
			if (!argument.Contains(' ') && !argument.Contains('"') &&
				!argument.Contains('\t') && !argument.Contains('\n'))
			{
				return argument;
			}

			// Escape backslashes and quotes
			var escaped = argument.Replace("\\", "\\\\").Replace("\"", "\\\"");
			return $"\"{escaped}\"";
		}
		else
		{
			// Unix escaping - use single quotes for most cases
			if (!argument.Contains('\''))
			{
				if (argument.Any(c => char.IsWhiteSpace(c) || "\"\\$`!".Contains(c)))
				{
					return $"'{argument}'";
				}
				return argument;
			}

			// Contains single quotes - escape them
			var escaped = argument.Replace("'", "'\\''");
			return $"'{escaped}'";
		}
	}
}
