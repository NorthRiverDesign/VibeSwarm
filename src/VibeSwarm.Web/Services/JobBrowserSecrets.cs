using System.Text;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Web.Services;

/// <summary>
/// The run's Playwright MCP secrets: a dotenv file of each credential's password and token, by
/// variable name. Playwright MCP types a secret's value when the agent types its name, and masks
/// the value on every page it reports, so a login never passes through the transcript. The file
/// sits in the run's helper directory, which goes when the run ends.
/// </summary>
public static class JobBrowserSecrets
{
	public static string GetFilePath(Guid jobId)
		=> Path.Combine(Path.GetDirectoryName(JobHelperCommand.GetScriptPath(jobId))!, "browser-secrets.env");

	/// <summary>
	/// Secrets files on disk, by job. A run removes its own as it ends; one still here after a
	/// crash or kill is found by this at startup.
	/// </summary>
	public static Dictionary<Guid, string> FindAll()
	{
		var files = new Dictionary<Guid, string>();
		var helpersRoot = Path.GetDirectoryName(Path.GetDirectoryName(JobHelperCommand.GetScriptPath(Guid.Empty))!)!;
		if (!Directory.Exists(helpersRoot))
		{
			return files;
		}

		foreach (var directory in Directory.EnumerateDirectories(helpersRoot))
		{
			if (Guid.TryParseExact(Path.GetFileName(directory), "N", out var jobId) && File.Exists(GetFilePath(jobId)))
			{
				files[jobId] = GetFilePath(jobId);
			}
		}

		return files;
	}

	/// <summary>
	/// Writes the run's secrets, readable only by VibeSwarm's user, and sets each credential's
	/// <see cref="Credential.BrowserSecretNames"/>. Returns the file's path, or null when there is nothing to write.
	/// </summary>
	public static string? Write(Guid jobId, IReadOnlyList<Credential> credentials)
	{
		var builder = new StringBuilder();
		foreach (var credential in credentials)
		{
			var names = new List<string>();
			foreach (var (name, value) in CredentialVariables.GetSecrets(credential))
			{
				var line = FormatLine(name, value);
				if (line != null)
				{
					builder.Append(line).Append('\n');
					names.Add(name);
				}
			}

			credential.BrowserSecretNames = names;
		}

		if (builder.Length == 0)
		{
			return null;
		}

		var path = GetFilePath(jobId);
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.Delete(path);
		var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
		if (!OperatingSystem.IsWindows())
		{
			options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
		}

		using (var stream = new FileStream(path, options))
		using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
		{
			writer.Write(builder.ToString());
		}

		return path;
	}

	/// <summary>
	/// One dotenv line that reads back as exactly <paramref name="value"/>, or null when no quoting
	/// can carry it. Single and backtick quotes are taken literally; double quotes turn \n and \r
	/// into line breaks, so they are used only for a value without those. A value with a line break,
	/// or with every kind of quote, is left out: a mangled password would lock the account out.
	/// </summary>
	internal static string? FormatLine(string name, string value)
	{
		if (string.IsNullOrEmpty(value) || value.Contains('\n') || value.Contains('\r'))
		{
			return null;
		}

		if (!value.Contains('\''))
		{
			return $"{name}='{value}'";
		}

		if (!value.Contains('`'))
		{
			return $"{name}=`{value}`";
		}

		if (!value.Contains('"') && !value.Contains("\\n", StringComparison.Ordinal) && !value.Contains("\\r", StringComparison.Ordinal))
		{
			return $"{name}=\"{value}\"";
		}

		return null;
	}
}
