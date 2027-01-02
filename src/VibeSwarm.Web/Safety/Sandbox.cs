using System.Diagnostics;
using System.Text;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Utilities;

namespace VibeSwarm.Web.Safety;

/// <summary>Thrown instead of running a protected project's code without a sandbox.</summary>
public sealed class SandboxUnavailableException(string message) : InvalidOperationException(message);

public sealed record SandboxOptions
{
	/// <summary>The coding CLI being run, whose sign-in and sessions the sandbox then holds.</summary>
	public ProviderType? Provider { get; init; }

	public bool Network { get; init; } = true;

	/// <summary>Uses the project's sandbox home, kept between jobs. Otherwise the home is empty and thrown away.</summary>
	public bool KeepHome { get; init; } = true;

	/// <summary>Only for VibeSwarm's own git commands that record something in <c>.git/config</c>.</summary>
	public bool WritableGitConfig { get; init; }

	/// <summary>Names of variables VibeSwarm set for this process, which stay.</summary>
	public IReadOnlyCollection<string> KeepEnvironment { get; init; } = [];

	public IEnumerable<string?> ReadOnlyPaths { get; init; } = [];
	public IEnumerable<string?> WritablePaths { get; init; } = [];
}

/// <summary>
/// Runs a protected project's processes with bubblewrap. The process sees the system read-only,
/// the project's checkout, a home folder that belongs to that project alone and the internet. It
/// doesn't see the user's home (SSH keys, tokens, other projects), VibeSwarm's own files and
/// environment, other processes, or the sockets of Docker, systemd and D-Bus; and sudo has no
/// effect. Git's config and hooks are read-only, because VibeSwarm's own git reads them later.
/// </summary>
public static class Sandbox
{
	/// <summary>More folders to show read-only, separated like PATH, for tools kept in unusual places.</summary>
	public const string ExtraPathsVariable = "VIBESWARM_SANDBOX_PATHS";

	private static readonly TimeSpan RetryUnavailableAfter = TimeSpan.FromMinutes(1);

	private static readonly string[] SystemFolders = ["/usr", "/opt", "/etc", "/sys", "/nix", "/snap", "/home/linuxbrew", "/var/cache/fontconfig"];
	private static readonly string[] SystemLinks = ["/bin", "/sbin", "/lib", "/lib32", "/lib64", "/libx32"];

	// Tools people install in their home folder. Never a folder that also holds tokens.
	private static readonly string[] HomeTools =
	[
		".local/bin", ".local/lib", ".local/node", ".local/share/claude", ".local/share/fnm", ".local/share/mise", ".local/share/uv",
		".local/share/pipx", ".nvm", ".fnm", ".volta", ".pyenv", ".rbenv", ".asdf", ".sdkman", ".rustup", ".cargo/bin", "go/bin",
		".bun/bin", ".deno/bin", ".opencode/bin", ".npm-global", ".npm-packages", "bin", ".cache/ms-playwright", ".cache/copilot/pkg", ".gitconfig", ".config/git",
		".dotnet/sdk", ".dotnet/shared", ".dotnet/host", ".dotnet/packs", ".dotnet/sdk-manifests", ".dotnet/metadata", ".dotnet/templates", ".dotnet/library-packs", ".dotnet/tools"
	];

	// Folders that mix tools with private data, or with files the tools write: a tool found in one is
	// shown by itself. .NET keeps its locks in .dotnet, and pnpm its package store beside its command.
	private static readonly string[] MixedHomeFolders = ["", ".local", ".local/share", ".config", ".cache", ".dotnet", ".local/share/pnpm"];

	private static readonly object ProbeLock = new();
	private static (string? Reason, DateTime CheckedAt)? _probe;

	/// <summary>Why protected projects can't run on this host, or null when they can.</summary>
	public static string? UnavailableReason
	{
		get
		{
			lock (ProbeLock)
			{
				if (_probe is not { } probe || (probe.Reason != null && DateTime.UtcNow - probe.CheckedAt > RetryUnavailableAfter))
				{
					_probe = probe = (Probe(), DateTime.UtcNow);
				}

				return probe.Reason;
			}
		}
	}

	/// <summary>
	/// Changes <paramref name="startInfo"/> to run the same command in the sandbox. Throws rather
	/// than leave it as it was when this host has no working sandbox.
	/// </summary>
	public static void Wrap(ProcessStartInfo startInfo, ProtectedCheckout checkout, SandboxOptions? options = null)
	{
		options ??= new SandboxOptions();
		if (UnavailableReason is { } reason)
		{
			throw new SandboxUnavailableException(reason);
		}

		var home = HomeDirectory(startInfo.Environment);
		var workingDirectory = string.IsNullOrEmpty(startInfo.WorkingDirectory) ? checkout.Root : startInfo.WorkingDirectory;
		SandboxEnvironment.Filter(startInfo.Environment, options.Provider, options.KeepEnvironment);
		startInfo.Environment["HOME"] = home;
		var arguments = BuildArguments(checkout, options, home, workingDirectory, startInfo.Environment, startInfo.FileName);
		// The shell is the sandbox's first process: as it ends, the kernel ends all the others, so
		// nothing a build left running lives on. It ignores a request to stop, which leaves the
		// command time to finish.
		arguments.AddRange(["--as-pid-1", "--", "/bin/sh", "-c", "\"$@\"; exit $?", "sh"]);
		Launch(startInfo, arguments);
	}

	private static void Launch(ProcessStartInfo startInfo, List<string> arguments)
	{
		arguments.Add(startInfo.FileName);
		if (startInfo.ArgumentList.Count > 0 || string.IsNullOrEmpty(startInfo.Arguments))
		{
			arguments.AddRange(startInfo.ArgumentList);
			startInfo.ArgumentList.Clear();
			foreach (var argument in arguments)
			{
				startInfo.ArgumentList.Add(argument);
			}
		}
		else
		{
			// The command's own arguments are already one quoted string: keep it as it is.
			startInfo.Arguments = $"{string.Join(' ', arguments.Select(Quote))} {startInfo.Arguments}";
		}

		startInfo.FileName = FindBubblewrap()!;
		startInfo.WorkingDirectory = "/";
	}

	/// <summary>
	/// For git and gh contacting a remote, which need the user's sign-in: they see the host as it
	/// is, but can write only the git folder. Code run by a job can leave links there, such as
	/// <c>FETCH_HEAD</c> pointing at a shell profile, and git writes through them.
	/// </summary>
	internal static void WrapRemoteCommand(ProcessStartInfo startInfo, GitDirectories git)
	{
		var knownHosts = Path.Combine(HomeDirectory(startInfo.Environment), ".ssh", "known_hosts");
		List<string> arguments =
		[
			"--unshare-user", "--unshare-pid", "--unshare-ipc", "--cap-drop", "ALL",
			"--ro-bind", "/", "/", "--dev", "/dev", "--proc", "/proc",
			"--bind-try", knownHosts, knownHosts, "--bind", git.CommonDirectory, git.CommonDirectory
		];

		// Root's files belong to nobody in here, and ssh refuses to include configuration owned by a stranger.
		const string sshConfigs = "/etc/ssh/ssh_config.d";
		if (Directory.Exists(sshConfigs))
		{
			arguments.AddRange(["--tmpfs", sshConfigs]);
		}

		arguments.AddRange(["--chdir", startInfo.WorkingDirectory, "--"]);
		Launch(startInfo, arguments);
	}

	/// <summary>
	/// Writes a script that runs <paramref name="fileName"/> in the sandbox with whatever arguments
	/// it is given, for a library that starts the process itself. The caller deletes it.
	/// </summary>
	/// <param name="sandboxEnvironment">The whole environment to start the script with.</param>
	public static string WriteLauncher(
		string fileName, string workingDirectory, ProtectedCheckout checkout, SandboxOptions options,
		IReadOnlyDictionary<string, string> environment, out Dictionary<string, string> sandboxEnvironment)
	{
		var startInfo = new ProcessStartInfo(fileName) { WorkingDirectory = workingDirectory };
		PlatformHelper.ConfigureForCrossPlatform(startInfo);
		foreach (var (name, value) in environment)
		{
			startInfo.Environment[name] = value;
		}

		Wrap(startInfo, checkout, options);
		sandboxEnvironment = startInfo.Environment.Where(pair => pair.Value != null).ToDictionary(pair => pair.Key, pair => pair.Value!);

		// Beside the project's sandbox home, where nothing in the sandbox can reach it.
		var path = Path.Combine(Path.GetDirectoryName(checkout.HomeDirectory)!, $"launch-{Guid.NewGuid():N}.sh");
		var command = string.Join(' ', startInfo.ArgumentList.Prepend(startInfo.FileName).Select(argument => $"'{argument.Replace("'", "'\\''")}'"));
		File.WriteAllText(path, $"#!/bin/sh\nexec {command} \"$@\"\n");
		if (!OperatingSystem.IsWindows())
		{
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}

		return path;
	}

	private static List<string> BuildArguments(
		ProtectedCheckout checkout, SandboxOptions options, string home, string workingDirectory, IDictionary<string, string?> environment, string executable)
	{
		if (checkout.Roots.FirstOrDefault(root => CheckoutSafety.IsInside(CheckoutSafety.RealPath(home), CheckoutSafety.RealPath(root))) is { } aroundHome)
		{
			throw new SandboxUnavailableException($"The project's folder, {aroundHome}, contains your home folder, so a sandbox can't keep the two apart. Move the project into a folder of its own.");
		}

		List<string> arguments = [.. IsolationArguments()];
		if (!options.Network)
		{
			arguments.Add("--unshare-net");
		}

		if (options.KeepHome)
		{
			Directory.CreateDirectory(checkout.HomeDirectory);
			arguments.AddRange(["--bind", checkout.HomeDirectory, home]);
		}
		else
		{
			arguments.AddRange(["--tmpfs", home]);
		}

		foreach (var tool in FindTools(home, executable, environment))
		{
			arguments.AddRange(["--ro-bind-try", tool, tool]);
		}

		if (options.Provider is { } provider)
		{
			ProviderSandboxState.Append(arguments, provider, checkout, home, workingDirectory, environment);
		}

		AppendProject(arguments, checkout, options, workingDirectory);

		// What's in the checkout is there already, and a folder around it would cover it.
		foreach (var path in options.ReadOnlyPaths.OfType<string>().Select(path => path.Trim()).Where(path => path.Length > 0)
			.Where(path => !CheckoutSafety.IsInside(path, checkout.FilesDirectory))
			.Where(path => checkout.Roots.All(root =>
				!CheckoutSafety.IsInside(root, path) && (!CheckoutSafety.IsInside(path, root) || CheckoutSafety.IsInside(path, CheckoutSafety.DataRoot)))))
		{
			arguments.AddRange(["--ro-bind-try", path, path]);
		}

		foreach (var path in options.WritablePaths.Where(path => !string.IsNullOrWhiteSpace(path)))
		{
			arguments.AddRange(["--bind-try", path!, path!]);
		}

		arguments.AddRange(["--chdir", workingDirectory]);
		return arguments;
	}

	private static IEnumerable<string> IsolationArguments()
	{
		// Not --die-with-parent: Linux takes the thread that started a process for its parent, and
		// .NET retires idle threads, so a long agent run would be killed at random.
		List<string> arguments =
		[
			"--unshare-user", "--unshare-pid", "--unshare-ipc", "--unshare-uts", "--unshare-cgroup-try", "--cap-drop", "ALL"
		];

		foreach (var folder in SystemFolders.Where(Directory.Exists))
		{
			arguments.AddRange(["--ro-bind", folder, folder]);
		}

		foreach (var link in SystemLinks.Where(Path.Exists))
		{
			var target = new DirectoryInfo(link).LinkTarget;
			arguments.AddRange(target == null ? ["--ro-bind", link, link] : ["--symlink", target, link]);
		}

		arguments.AddRange(["--proc", "/proc", "--dev", "/dev", "--tmpfs", "/run", "--perms", "1777", "--tmpfs", "/tmp", "--perms", "1777", "--tmpfs", "/var/tmp"]);

		// Often a link into /run, which is empty in the sandbox.
		if (File.ResolveLinkTarget("/etc/resolv.conf", returnFinalTarget: true)?.FullName is { } resolver && !resolver.StartsWith("/etc/", StringComparison.Ordinal))
		{
			arguments.AddRange(["--ro-bind-try", resolver, resolver]);
		}

		return arguments;
	}

	private static void AppendProject(List<string> arguments, ProtectedCheckout checkout, SandboxOptions options, string workingDirectory)
	{
		arguments.AddRange(["--bind", checkout.Root, checkout.Root]);
		// One that is missing only matters to the jobs working in it, and those stop before they get here.
		foreach (var root in checkout.OtherRoots)
		{
			arguments.AddRange(["--bind-try", root, root]);
		}

		foreach (var folder in (string[])[checkout.WorktreesDirectory, checkout.WorkDirectory, checkout.FilesDirectory])
		{
			Directory.CreateDirectory(folder);
			arguments.AddRange(["--bind", folder, folder]);
		}

		// The git folder is a mount of its own, so it can't be renamed away and replaced by one with
		// another config; the same goes for the file that links a worktree to it.
		foreach (var git in checkout.Roots.Select(GitDirectories.Find).OfType<GitDirectories>().DistinctBy(git => git.CommonDirectory))
		{
			arguments.AddRange(["--bind", git.CommonDirectory, git.CommonDirectory]);
			foreach (var source in git.ProgramSources().Where(source => !options.WritableGitConfig || source != Path.Combine(git.CommonDirectory, "config")))
			{
				arguments.AddRange(["--ro-bind", source, source]);
			}
		}

		foreach (var folder in checkout.Roots.Append(workingDirectory).Distinct())
		{
			var pointer = Path.Combine(folder, ".git");
			if (File.Exists(pointer))
			{
				arguments.AddRange(["--ro-bind", pointer, pointer]);
			}
		}

		// A project can hold VibeSwarm itself: its settings and data stay hidden there too.
		foreach (var own in (string[])[AppContext.BaseDirectory, CheckoutSafety.DataRoot])
		{
			var folder = Path.TrimEndingDirectorySeparator(own);
			if (Directory.Exists(folder) && checkout.Roots.Any(root => CheckoutSafety.IsInside(folder, root)) && !CheckoutSafety.IsInside(checkout.WorkDirectory, folder))
			{
				arguments.AddRange(["--tmpfs", folder]);
			}
		}
	}

	/// <summary>
	/// The tools in the user's home folder a build may need: the usual places, every PATH folder,
	/// and what the commands in those link to.
	/// </summary>
	internal static IReadOnlyList<string> FindTools(string home, string executable, IDictionary<string, string?> environment)
	{
		var tools = new List<string>();
		void Add(string path)
		{
			if (Path.Exists(path) && !tools.Any(tool => CheckoutSafety.IsInside(path, tool)))
			{
				tools.Add(path);
			}
		}

		foreach (var tool in HomeTools)
		{
			Add(Path.Combine(home, tool));
		}

		var pathFolders = (environment.TryGetValue("PATH", out var path) ? path ?? string.Empty : string.Empty)
			.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
			.Where(folder => folder != home && CheckoutSafety.IsInside(folder, home) && Directory.Exists(folder))
			.ToList();
		foreach (var folder in pathFolders)
		{
			var isMixed = IsMixedFolder(home, folder);
			if (!isMixed)
			{
				Add(folder);
			}

			foreach (var command in Directory.EnumerateFiles(folder).Where(file => !isMixed || IsExecutable(file)))
			{
				AddTargetOf(command);
			}
		}

		if (Path.IsPathRooted(executable))
		{
			AddTargetOf(executable);
		}

		foreach (var extra in (Environment.GetEnvironmentVariable(ExtraPathsVariable) ?? string.Empty)
			.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
			.Where(Path.IsPathRooted))
		{
			Add(extra);
		}

		return tools;

		void AddTargetOf(string command)
		{
			var target = CheckoutSafety.RealPath(command);
			if (!File.Exists(target) || SystemFolders.Any(folder => CheckoutSafety.IsInside(target, folder)))
			{
				return;
			}

			if (!CheckoutSafety.IsInside(target, home))
			{
				Add(target);
				Add(command);
				return;
			}

			// "<tool>/bin/<command>" needs the rest of <tool>; anything else just its own folder.
			// Outside the dot-folders where tools live, a link can lead into another project.
			var folder = Path.GetDirectoryName(target)!;
			var root = Path.GetFileName(folder) == "bin" ? Path.GetDirectoryName(folder)! : folder;
			var isToolFolder = Path.GetRelativePath(home, target).StartsWith('.');
			Add(isToolFolder && !IsMixedFolder(home, root) ? root : isToolFolder && !IsMixedFolder(home, folder) ? folder : target);
			Add(command);
		}
	}

	private static bool IsExecutable(string file) =>
		!OperatingSystem.IsWindows() && (File.GetUnixFileMode(file) & UnixFileMode.UserExecute) != 0;

	private static bool IsMixedFolder(string home, string folder)
	{
		var relative = Path.GetRelativePath(home, folder);
		return MixedHomeFolders.Contains(relative == "." ? string.Empty : relative) || relative.StartsWith(".ssh", StringComparison.Ordinal);
	}

	private static string HomeDirectory(IDictionary<string, string?> environment) =>
		environment.TryGetValue("HOME", out var home) && !string.IsNullOrWhiteSpace(home)
			? Path.TrimEndingDirectorySeparator(home)
			: Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

	private static string? FindBubblewrap() =>
		PlatformHelper.GetEnhancedPath()
			.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
			.Select(folder => Path.Combine(folder, "bwrap"))
			.FirstOrDefault(File.Exists);

	/// <summary>Starts an empty sandbox: containers and hardened kernels can have the command and still refuse.</summary>
	private static string? Probe()
	{
		const string orTrust = "or mark the project as your own code to run its jobs without a sandbox.";
		if (!OperatingSystem.IsLinux())
		{
			return $"Code you haven't marked as your own runs in a sandbox, which needs Linux with bubblewrap. Run VibeSwarm there, {orTrust}";
		}

		if (FindBubblewrap() is not { } bubblewrap)
		{
			return $"Code you haven't marked as your own runs in a sandbox, which needs bubblewrap. Install it (sudo apt install bubblewrap), {orTrust}";
		}

		try
		{
			var startInfo = new ProcessStartInfo(bubblewrap) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
			foreach (var argument in IsolationArguments().Concat(["--", "/usr/bin/env", "true"]))
			{
				startInfo.ArgumentList.Add(argument);
			}

			using var process = Process.Start(startInfo)!;
			var error = process.StandardError.ReadToEndAsync();
			if (!process.WaitForExit(TimeSpan.FromSeconds(10)))
			{
				process.Kill(entireProcessTree: true);
				return $"Bubblewrap didn't start on this host. Check it, {orTrust}";
			}

			return process.ExitCode == 0 ? null : $"Bubblewrap can't create a sandbox on this host ({error.Result.Trim()}). Allow unprivileged user namespaces, {orTrust}";
		}
		catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
		{
			return $"Bubblewrap can't run on this host ({ex.Message}). Reinstall it, {orTrust}";
		}
	}

	/// <summary>Quotes an argument the way .NET splits <see cref="ProcessStartInfo.Arguments"/> on Unix.</summary>
	internal static string Quote(string argument)
	{
		if (argument.Length > 0 && !argument.Any(c => char.IsWhiteSpace(c) || c is '"' or '\\'))
		{
			return argument;
		}

		var quoted = new StringBuilder("\"");
		var backslashes = 0;
		foreach (var c in argument)
		{
			if (c == '\\')
			{
				backslashes++;
				continue;
			}

			quoted.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes).Append(c);
			backslashes = 0;
		}

		return quoted.Append('\\', backslashes * 2).Append('"').ToString();
	}
}
