using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VibeSwarm.Shared.Providers.Claude;

/// <summary>
/// Records Claude Code's workspace trust for a job's checkout, so unattended runs in a project
/// nobody opened interactively behave like runs in one somebody did.
/// </summary>
/// <remarks>
/// In <c>-p</c> mode Claude Code (2.1.346) never shows the trust dialog. In an untrusted folder it
/// keeps hooks and project settings env off and ignores settings committed under <c>.claude/</c>,
/// printing "this workspace has not been trusted ... or set projects["&lt;path&gt;"]
/// .hasTrustDialogAccepted: true in ~/.claude.json". That is the record this class writes. A
/// trusted parent folder doesn't count, and the key is the canonical git root: a subdirectory, a
/// symlinked path or a linked worktree (swarm members) all use the main checkout's real path.
///
/// The file holds the sign-in and every running <c>claude</c> process rewrites it, so this fails
/// closed: nothing is written unless the file exists, parses, and Claude's own lock (a
/// <c>.claude.json.lock</c> directory, proper-lockfile) can be taken. The edit touches one key,
/// re-reads the file under the lock, and lands with an atomic rename.
/// </remarks>
internal static class ClaudeWorkspaceTrust
{
	internal const string ConfigFileName = ".claude.json";
	internal const string TrustPropertyName = "hasTrustDialogAccepted";

	private static readonly TimeSpan DefaultLockWait = TimeSpan.FromSeconds(3);
	private static readonly TimeSpan LockRetryDelay = TimeSpan.FromMilliseconds(100);
	// Claude writes the file as JSON.stringify(config, null, 2), which escapes only what JSON requires.
	private static readonly JsonWriterOptions WriteOptions = new()
	{
		Indented = true,
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
	};

	internal enum Outcome
	{
		/// <summary>The record was already there; nothing was written.</summary>
		AlreadyTrusted,
		/// <summary>The record was written.</summary>
		Trusted,
		/// <summary>Not attempted: no config file yet, no directory, or an unsupported platform.</summary>
		Skipped,
		/// <summary>Claude's config lock stayed held; the run goes ahead untrusted.</summary>
		LockBusy,
		/// <summary>The file couldn't be read, parsed or replaced; it was left as it was.</summary>
		Failed,
	}

	internal readonly record struct Result(Outcome Outcome, string? TrustKey, string? ConfigFilePath, string? Detail = null);

	/// <summary>
	/// The global config file the Claude process will read: <c>$CLAUDE_CONFIG_DIR/.claude.json</c>,
	/// else <c>$HOME/.claude.json</c>. Values in <paramref name="processEnvironment"/> (what the
	/// provider passes the child) win over the service's own environment.
	/// </summary>
	internal static string? ResolveConfigFilePath(IReadOnlyDictionary<string, string>? processEnvironment)
	{
		var configDirectory = Lookup(processEnvironment, "CLAUDE_CONFIG_DIR");
		if (!string.IsNullOrWhiteSpace(configDirectory))
		{
			return Path.Combine(configDirectory, ConfigFileName);
		}

		var home = Lookup(processEnvironment, "HOME");
		if (string.IsNullOrWhiteSpace(home))
		{
			home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		}

		return string.IsNullOrWhiteSpace(home) ? null : Path.Combine(home, ConfigFileName);
	}

	/// <summary>
	/// The key Claude Code files trust under for <paramref name="directory"/>: the real path of the
	/// enclosing repository's main checkout, or of the directory itself outside git.
	/// </summary>
	internal static string ResolveTrustKey(string directory)
	{
		var path = ResolveRealPath(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)));
		for (var current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
		{
			var dotGit = Path.Combine(current, ".git");
			if (Directory.Exists(dotGit))
			{
				return current;
			}

			if (File.Exists(dotGit))
			{
				return ResolveLinkedWorktreeMainRoot(current, dotGit) ?? current;
			}
		}

		return path;
	}

	/// <summary>
	/// Makes sure <paramref name="configFilePath"/> trusts <paramref name="directory"/>, writing the
	/// record only when it is missing or false.
	/// </summary>
	internal static Result EnsureTrusted(string configFilePath, string directory, TimeSpan? lockWait = null)
	{
		if (OperatingSystem.IsWindows())
		{
			return new Result(Outcome.Skipped, null, configFilePath, "not supported on Windows");
		}

		if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
		{
			return new Result(Outcome.Skipped, null, configFilePath, "the working directory does not exist");
		}

		string trustKey;
		try
		{
			trustKey = ResolveTrustKey(directory);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
		{
			return new Result(Outcome.Failed, null, configFilePath, ex.Message);
		}

		// Claude creates the file on its first run. Never create, repair or replace it here.
		if (!File.Exists(configFilePath))
		{
			return new Result(Outcome.Skipped, trustKey, configFilePath, "Claude Code has no config file yet");
		}

		// Most runs end here: read without the lock and leave if the record is already set.
		var current = TryReadIsTrusted(configFilePath, trustKey, out var readError);
		if (current == null)
		{
			return new Result(Outcome.Failed, trustKey, configFilePath, readError);
		}

		if (current == true)
		{
			return new Result(Outcome.AlreadyTrusted, trustKey, configFilePath);
		}

		var lockPath = configFilePath + ".lock";
		if (!TryAcquireLock(lockPath, lockWait ?? DefaultLockWait))
		{
			return new Result(Outcome.LockBusy, trustKey, configFilePath, "Claude Code's config lock stayed held");
		}

		try
		{
			return WriteTrustUnderLock(configFilePath, trustKey);
		}
		finally
		{
			try
			{
				Directory.Delete(lockPath);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				// Claude treats a lock older than ten seconds as stale and removes it itself.
			}
		}
	}

	[UnsupportedOSPlatform("windows")]
	private static Result WriteTrustUnderLock(string configFilePath, string trustKey)
	{
		string? tempPath = null;
		try
		{
			// Re-read under the lock: another process may have saved since the first read.
			var text = File.ReadAllText(configFilePath);
			if (JsonNode.Parse(text) is not JsonObject root)
			{
				return new Result(Outcome.Failed, trustKey, configFilePath, "the config file is not a JSON object");
			}

			if (root["projects"] is null)
			{
				root["projects"] = new JsonObject();
			}

			if (root["projects"] is not JsonObject projects)
			{
				return new Result(Outcome.Failed, trustKey, configFilePath, "\"projects\" is not a JSON object");
			}

			if (projects[trustKey] is null)
			{
				projects[trustKey] = new JsonObject();
			}

			if (projects[trustKey] is not JsonObject project)
			{
				return new Result(Outcome.Failed, trustKey, configFilePath, "the project entry is not a JSON object");
			}

			if (IsTrue(project[TrustPropertyName]))
			{
				return new Result(Outcome.AlreadyTrusted, trustKey, configFilePath);
			}

			project[TrustPropertyName] = true;

			var directory = Path.GetDirectoryName(configFilePath)!;
			tempPath = Path.Combine(directory, $"{ConfigFileName}.vibeswarm-{Guid.NewGuid():N}.tmp");
			var mode = File.GetUnixFileMode(configFilePath);
			using (var stream = new FileStream(tempPath, new FileStreamOptions
			{
				Mode = FileMode.CreateNew,
				Access = FileAccess.Write,
				UnixCreateMode = mode,
			}))
			{
				using (var writer = new Utf8JsonWriter(stream, WriteOptions))
				{
					root.WriteTo(writer);
				}

				stream.Flush(flushToDisk: true);
			}

			File.Move(tempPath, configFilePath, overwrite: true);
			tempPath = null;
			return new Result(Outcome.Trusted, trustKey, configFilePath);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
		{
			return new Result(Outcome.Failed, trustKey, configFilePath, ex.Message);
		}
		finally
		{
			if (tempPath != null)
			{
				try
				{
					File.Delete(tempPath);
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
				}
			}
		}
	}

	/// <summary>True or false for the record, or null when the file can't be read as JSON.</summary>
	private static bool? TryReadIsTrusted(string configFilePath, string trustKey, out string? error)
	{
		error = null;
		try
		{
			using var stream = File.OpenRead(configFilePath);
			using var document = JsonDocument.Parse(stream);
			if (document.RootElement.ValueKind != JsonValueKind.Object)
			{
				error = "the config file is not a JSON object";
				return null;
			}

			return document.RootElement.TryGetProperty("projects", out var projects)
				&& projects.ValueKind == JsonValueKind.Object
				&& projects.TryGetProperty(trustKey, out var project)
				&& project.ValueKind == JsonValueKind.Object
				&& project.TryGetProperty(TrustPropertyName, out var trusted)
				&& trusted.ValueKind == JsonValueKind.True;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
		{
			error = ex.Message;
			return null;
		}
	}

	private static bool IsTrue(JsonNode? node) =>
		node is JsonValue value && value.GetValueKind() == JsonValueKind.True;

	/// <summary>
	/// Takes the lock the way proper-lockfile does: creating the directory is the lock, so creation
	/// must fail when it already exists. <see cref="Directory.CreateDirectory(string)"/> succeeds on
	/// an existing directory, so this runs mkdir, which doesn't. A held lock is waited on, never
	/// removed: a stale one is Claude's to clear.
	/// </summary>
	private static bool TryAcquireLock(string lockPath, TimeSpan wait)
	{
		var deadline = DateTime.UtcNow + wait;
		while (true)
		{
			if (TryMakeDirectoryExclusive(lockPath))
			{
				return true;
			}

			if (DateTime.UtcNow >= deadline)
			{
				return false;
			}

			Thread.Sleep(LockRetryDelay);
		}
	}

	private static bool TryMakeDirectoryExclusive(string path)
	{
		var startInfo = new ProcessStartInfo(File.Exists("/bin/mkdir") ? "/bin/mkdir" : "mkdir")
		{
			UseShellExecute = false,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
		};
		startInfo.ArgumentList.Add("--");
		startInfo.ArgumentList.Add(path);

		try
		{
			using var process = Process.Start(startInfo);
			if (process == null)
			{
				return false;
			}

			process.StandardOutput.ReadToEnd();
			process.StandardError.ReadToEnd();
			if (!process.WaitForExit(5000))
			{
				try { process.Kill(); } catch (InvalidOperationException) { }
				return false;
			}

			return process.ExitCode == 0;
		}
		catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
		{
			return false;
		}
	}

	/// <summary>
	/// For a linked worktree (<c>.git</c> is a file naming <c>&lt;main&gt;/.git/worktrees/&lt;name&gt;</c>),
	/// the main checkout. Null for anything else, such as a submodule, which is its own root.
	/// </summary>
	private static string? ResolveLinkedWorktreeMainRoot(string worktreeRoot, string dotGitFile)
	{
		var line = File.ReadLines(dotGitFile).FirstOrDefault()?.Trim();
		const string prefix = "gitdir:";
		if (line == null || !line.StartsWith(prefix, StringComparison.Ordinal))
		{
			return null;
		}

		var gitDirectory = Path.GetFullPath(line[prefix.Length..].Trim(), worktreeRoot);
		var commonDirFile = Path.Combine(gitDirectory, "commondir");
		if (!File.Exists(commonDirFile))
		{
			return null;
		}

		var commonDirectory = Path.TrimEndingDirectorySeparator(
			Path.GetFullPath(File.ReadAllText(commonDirFile).Trim(), gitDirectory));
		if (!string.Equals(Path.GetFileName(commonDirectory), ".git", StringComparison.Ordinal))
		{
			return null;
		}

		var mainRoot = Path.GetDirectoryName(commonDirectory);
		return string.IsNullOrEmpty(mainRoot) ? null : ResolveRealPath(mainRoot);
	}

	/// <summary>Resolves symbolic links in every component of an absolute path.</summary>
	internal static string ResolveRealPath(string fullPath)
	{
		var root = Path.GetPathRoot(fullPath);
		if (string.IsNullOrEmpty(root))
		{
			return fullPath;
		}

		var resolved = root;
		var parts = fullPath[root.Length..].Split(
			[Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
			StringSplitOptions.RemoveEmptyEntries);
		foreach (var part in parts)
		{
			var next = Path.Combine(resolved, part);
			try
			{
				var info = new DirectoryInfo(next);
				if (info.LinkTarget != null && info.ResolveLinkTarget(returnFinalTarget: true) is { } target)
				{
					next = Path.TrimEndingDirectorySeparator(target.FullName);
				}
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				// A loop or an unreadable link: keep the path as given.
			}

			resolved = next;
		}

		return resolved;
	}

	private static string? Lookup(IReadOnlyDictionary<string, string>? environment, string name) =>
		environment != null && environment.TryGetValue(name, out var value)
			? value
			: Environment.GetEnvironmentVariable(name);
}
