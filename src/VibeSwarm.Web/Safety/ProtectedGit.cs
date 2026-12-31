using System.Diagnostics;
using System.Text.RegularExpressions;

namespace VibeSwarm.Web.Safety;

/// <summary>
/// Runs VibeSwarm's own git on a protected checkout. Git runs programs named in the repository's
/// config, attributes and nested repositories (hooks, filters, fsmonitor), and code run by a job
/// could have written any of those. So everything git does with the files happens in the sandbox,
/// offline. Only the commands that need the user's sign-in see the host, read-only; they are given
/// the git folder without the files, and are refused when the config could misuse that sign-in.
/// </summary>
internal static partial class ProtectedGit
{
	private static readonly HashSet<string> RemoteCommands = new(StringComparer.Ordinal) { "fetch", "push", "ls-remote" };
	private static readonly HashSet<string> ConfigCommands = new(StringComparer.Ordinal) { "remote", "branch", "checkout", "switch", "config" };

	private static readonly (string Key, string Value)[] SafeConfig =
	[
		("core.hooksPath", "/dev/null"),
		("core.fsmonitor", "false"),
		("submodule.recurse", "false"),
		("fetch.recurseSubmodules", "false"),
		("push.recurseSubmodules", "no"),
		("protocol.ext.allow", "never"),
		// The signing key stays out of the sandbox, and a failed signature would lose the commit.
		("commit.gpgSign", "false"),
		("tag.gpgSign", "false")
	];

	// In the sandbox a clean-up left running in the background would be cut off as git exits.
	private static readonly (string Key, string Value)[] SandboxConfig = [("gc.auto", "0"), ("maintenance.auto", "false")];

	/// <summary>
	/// Changes <paramref name="startInfo"/>, a git or gh command in <paramref name="checkout"/>, so it
	/// can't run the project's code on the host. Returns why it must not run at all, or null.
	/// </summary>
	public static async Task<string?> PrepareAsync(ProcessStartInfo startInfo, ProtectedCheckout checkout, CancellationToken cancellationToken)
	{
		var isGit = Path.GetFileNameWithoutExtension(startInfo.FileName) == "git";
		var subcommand = isGit ? FindSubcommand(startInfo.Arguments) : null;
		if (isGit && !RemoteCommands.Contains(subcommand ?? string.Empty))
		{
			if (Sandbox.UnavailableReason != null)
			{
				// No job runs here without a sandbox, so this only reads what the user put there.
				SetConfig(startInfo.Environment, SafeConfig);
				return null;
			}

			// Kept by name: the sandbox drops every variable it isn't told about.
			SetConfig(startInfo.Environment, [.. SafeConfig, .. SandboxConfig]);
			startInfo.Environment["GIT_LFS_SKIP_SMUDGE"] = "1";
			Sandbox.Wrap(startInfo, checkout, new SandboxOptions
			{
				Network = false,
				KeepHome = false,
				WritableGitConfig = ConfigCommands.Contains(subcommand ?? string.Empty),
				KeepEnvironment = [.. startInfo.Environment.Keys.Where(name => name.StartsWith("GIT_", StringComparison.Ordinal))]
			});
			return null;
		}

		if (GitDirectories.Find(startInfo.WorkingDirectory) is not { } git)
		{
			return null;
		}

		SetConfig(startInfo.Environment, SafeConfig);
		startInfo.Environment["GIT_DIR"] = git.GitDirectory;
		startInfo.Environment["GIT_COMMON_DIR"] = git.CommonDirectory;
		// An empty folder in place of the files: nested repositories among them have configs of their own.
		var emptyFolder = Path.Combine(checkout.HomeDirectory, "..", "empty");
		emptyFolder = Directory.CreateDirectory(Path.GetFullPath(emptyFolder)).FullName;
		startInfo.Environment["GIT_WORK_TREE"] = emptyFolder;
		startInfo.WorkingDirectory = emptyFolder;

		var settings = await ReadOwnSettingsAsync(startInfo, cancellationToken);
		if (settings == null)
		{
			return "Git didn't contact the remote: this checkout's git settings couldn't be read.";
		}

		if (subcommand == "push" && settings.Any(setting => IsRemoteUrl(setting.Key) && IsLocalPath(setting.Value)))
		{
			return "Git didn't push: the remote is a folder on this machine, and pushing there runs that folder's hooks. Mark the project as your own code to push to it.";
		}

		var risky = settings.Select(setting => setting.Key).Where(IsRiskySetting).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
		if (risky.Count > 0)
		{
			return $"Git didn't contact the remote: this checkout's own git settings ({string.Join(", ", risky)}) can run a program or redirect your sign-in. "
				+ "Remove them from .git/config, or mark the project as your own code.";
		}

		// Without a sandbox no job has run here, so nothing has had a chance to plant links.
		if (Sandbox.UnavailableReason == null)
		{
			Sandbox.WrapRemoteCommand(startInfo, git);
		}

		return null;
	}

	/// <summary>The first word of a git command line that is neither an option nor an option's value.</summary>
	internal static string? FindSubcommand(string arguments)
	{
		var words = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		var inQuotes = false;
		for (var i = 0; i < words.Length; i++)
		{
			var word = words[i];
			if (inQuotes)
			{
				inQuotes = word.Count(c => c == '"') % 2 == 0;
			}
			else if (word is "-c" or "-C")
			{
				// Its value follows, and may be quoted with spaces in it.
				i++;
				inQuotes = i < words.Length && words[i].Count(c => c == '"') % 2 == 1;
			}
			else if (!word.StartsWith('-'))
			{
				return word;
			}
		}

		return null;
	}

	internal static bool IsRiskySetting(string key) => RiskySetting().IsMatch(key);

	private static bool IsRemoteUrl(string key) =>
		key.StartsWith("remote.", StringComparison.OrdinalIgnoreCase)
		&& (key.EndsWith(".url", StringComparison.OrdinalIgnoreCase) || key.EndsWith(".pushurl", StringComparison.OrdinalIgnoreCase));

	/// <summary>Git's own rule: a scheme, or a host and a colon before any slash, means another machine.</summary>
	internal static bool IsLocalPath(string url)
	{
		if (url.Contains("://", StringComparison.Ordinal))
		{
			return url.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
		}

		var colon = url.IndexOf(':');
		return colon < 0 || url.AsSpan(0, colon).Contains('/');
	}

	/// <summary>The settings that come from the checkout itself rather than from the user, or null when git can't read them.</summary>
	private static async Task<IReadOnlyList<(string Key, string Value)>?> ReadOwnSettingsAsync(ProcessStartInfo original, CancellationToken cancellationToken)
	{
		var startInfo = new ProcessStartInfo("git")
		{
			WorkingDirectory = original.WorkingDirectory,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
			CreateNoWindow = true
		};
		foreach (var argument in (string[])["config", "--list", "--includes", "--show-scope", "-z"])
		{
			startInfo.ArgumentList.Add(argument);
		}

		foreach (var (name, value) in original.Environment)
		{
			startInfo.Environment[name] = value;
		}

		using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("git did not start.");
		var error = process.StandardError.ReadToEndAsync(cancellationToken);
		var output = await process.StandardOutput.ReadToEndAsync(cancellationToken);
		await process.WaitForExitAsync(cancellationToken);
		await error;
		if (process.ExitCode != 0)
		{
			return null;
		}

		// Scope and setting alternate, and a setting is its key, a line break and its value.
		return output.Split('\0').Chunk(2)
			.Where(pair => pair.Length == 2 && pair[0] is "local" or "worktree")
			.Select(pair => pair[1].Split('\n', 2))
			.Select(parts => (parts[0], parts.Length == 2 ? parts[1] : string.Empty))
			.ToList();
	}

	private static void SetConfig(IDictionary<string, string?> environment, IReadOnlyList<(string Key, string Value)> settings)
	{
		environment["GIT_CONFIG_COUNT"] = settings.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
		for (var i = 0; i < settings.Count; i++)
		{
			environment[$"GIT_CONFIG_KEY_{i}"] = settings[i].Key;
			environment[$"GIT_CONFIG_VALUE_{i}"] = settings[i].Value;
		}
	}

	[GeneratedRegex(
		@"^(core\.(sshcommand|gitproxy|askpass|alternaterefscommand)|credential\..+|remote\..+\.(uploadpack|receivepack|vcs|proxy)|url\..+|protocol\..+|include\.path|includeif\..+|hook\..+|http\.(.+\.)?(proxy.*|ssl.*|extraheader|cookiefile|curloptresolve))$",
		RegexOptions.IgnoreCase)]
	private static partial Regex RiskySetting();
}
