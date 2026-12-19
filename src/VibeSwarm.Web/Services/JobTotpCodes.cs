using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Web.Services;

/// <summary>
/// What a run's 2FA code commands may ask for: the current code of one of its own logins, with
/// its token, until the run ends. The keys stay in VibeSwarm; the agent only sees codes.
/// </summary>
public sealed class JobTotpSession
{
	public required Guid JobId { get; init; }
	public required string Token { get; init; }

	/// <summary>The run's 2FA keys, by environment.</summary>
	public required IReadOnlyDictionary<Guid, TotpKey> Keys { get; init; }
}

/// <summary>The 2FA code sessions of the runs in progress, by job.</summary>
public sealed class JobTotpSessions
{
	private readonly ConcurrentDictionary<Guid, JobTotpSession> _sessions = new();

	public void Register(JobTotpSession session) => _sessions[session.JobId] = session;

	/// <summary>The job's session when <paramref name="token"/> is its token; null otherwise.</summary>
	public JobTotpSession? Find(Guid jobId, string? token)
	{
		if (string.IsNullOrEmpty(token) || !_sessions.TryGetValue(jobId, out var session))
		{
			return null;
		}

		var expected = Encoding.UTF8.GetBytes(session.Token);
		var actual = Encoding.UTF8.GetBytes(token);
		return CryptographicOperations.FixedTimeEquals(expected, actual) ? session : null;
	}

	public void Remove(Guid jobId) => _sessions.TryRemove(jobId, out _);
}

/// <summary>
/// Writes the command a run prints a login's current 2FA code with (APP_&lt;NAME&gt;_TOTP). It sits
/// beside the run's <c>vibeswarm-ask</c>, which goes when the run ends.
/// </summary>
public static class JobTotpCommand
{
	public static string GetScriptPath(Guid jobId, Guid environmentId)
		=> Path.Combine(Path.GetDirectoryName(JobHelperCommand.GetScriptPath(jobId))!, $"totp-{environmentId:N}");

	/// <summary>Writes the command, readable only by VibeSwarm's user, and returns its path.</summary>
	public static string WriteScript(Guid jobId, Guid environmentId, string baseUrl, string token)
	{
		var path = GetScriptPath(jobId, environmentId);
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, BuildScript(
			$"{baseUrl}/api/jobs/{jobId}/environments/{environmentId}/totp",
			token,
			baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)));
		if (!OperatingSystem.IsWindows())
		{
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}

		return path;
	}

	internal static string BuildScript(string url, string token, bool selfSigned)
	{
		var insecure = selfSigned ? " -k" : string.Empty;
		return $"""
			#!/bin/sh
			# Prints the current 2FA code for one of this VibeSwarm job's environment logins.
			curl -sS{insecure} --max-time 60 -H '{JobHelperCommand.TokenHeader}: {token}' '{url}'
			echo

			""";
	}
}
