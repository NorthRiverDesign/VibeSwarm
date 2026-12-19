using System.Text.RegularExpressions;

namespace VibeSwarm.Shared.Services;

/// <summary>
/// A Server environment's ssh://user@host:port URL, checked so that every part is safe to pass
/// to ssh as an argument: no part can start with a dash and be read as an option.
/// </summary>
public sealed partial class ServerEnvironmentAddress
{
	public const string Scheme = "ssh";

	/// <summary>
	/// The options every unattended ssh to an environment uses: fail rather than ask for a
	/// password, give up on a dead host, and record a host seen for the first time instead of
	/// asking about it (a changed key still fails).
	/// </summary>
	public static readonly IReadOnlyList<string> NonInteractiveOptions =
	[
		"-o", "BatchMode=yes",
		"-o", "ConnectTimeout=15",
		"-o", "StrictHostKeyChecking=accept-new",
		"-o", "ServerAliveInterval=30"
	];

	private ServerEnvironmentAddress(string? user, string host, int? port)
	{
		User = user;
		Host = host;
		Port = port;
	}

	public string? User { get; }

	public string Host { get; }

	public int? Port { get; }

	/// <summary>What ssh takes as its destination: user@host, or the host (or ~/.ssh/config alias) alone.</summary>
	public string Destination => string.IsNullOrEmpty(User) ? Host : $"{User}@{Host}";

	/// <summary>The port and destination arguments, after any options.</summary>
	public IReadOnlyList<string> DestinationArguments => Port is int port
		? ["-p", port.ToString(System.Globalization.CultureInfo.InvariantCulture), Destination]
		: [Destination];

	public static bool TryParse(string? url, out ServerEnvironmentAddress address)
	{
		address = null!;
		if (string.IsNullOrWhiteSpace(url) ||
			!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
			!string.Equals(uri.Scheme, Scheme, StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}

		// ssh takes an IPv6 address bare (user@::1), so drop the URL's brackets.
		var host = uri.HostNameType == UriHostNameType.IPv6 ? uri.DnsSafeHost : uri.IdnHost;
		if (string.IsNullOrEmpty(host) || !HostPattern().IsMatch(host))
		{
			return false;
		}

		var user = Uri.UnescapeDataString(uri.UserInfo);
		if (user.Length > 0 && !UserPattern().IsMatch(user))
		{
			// A password in the URL (user:secret@host) fails here too: logins use the key.
			return false;
		}

		address = new ServerEnvironmentAddress(user.Length == 0 ? null : user, host, uri.IsDefaultPort || uri.Port <= 0 ? null : uri.Port);
		return true;
	}

	/// <summary>
	/// The whole command on one line, for when no wrapper script can be written: it needs a shell
	/// that splits words, such as bash.
	/// </summary>
	public string BuildInlineCommand(string? identityFile = null)
	{
		var parts = new List<string> { "ssh" };
		parts.AddRange(NonInteractiveOptions);
		if (!string.IsNullOrWhiteSpace(identityFile))
		{
			parts.Add("-i");
			parts.Add(identityFile);
		}

		parts.AddRange(DestinationArguments);
		return string.Join(' ', parts.Select(QuoteIfNeeded));
	}

	/// <summary>Single-quotes a value for a POSIX shell when it holds anything but safe characters.</summary>
	public static string QuoteIfNeeded(string value) =>
		SafeShellWordPattern().IsMatch(value) ? value : $"'{value.Replace("'", "'\\''", StringComparison.Ordinal)}'";

	// Letters, digits, dots, dashes and underscores (and colons for IPv6), never a leading dash.
	[GeneratedRegex(@"^[A-Za-z0-9_.:][A-Za-z0-9_.:-]*$")]
	private static partial Regex HostPattern();

	[GeneratedRegex(@"^[A-Za-z0-9_.][A-Za-z0-9_.-]*$")]
	private static partial Regex UserPattern();

	[GeneratedRegex(@"^[A-Za-z0-9_./:=@%+,-]+$")]
	private static partial Regex SafeShellWordPattern();
}
