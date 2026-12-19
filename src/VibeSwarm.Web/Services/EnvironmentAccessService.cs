using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Web.Services;

/// <summary>
/// Gives a job a ready-to-run ssh command for each Server environment.
/// </summary>
public interface IServerEnvironmentSsh
{
	/// <summary>
	/// A single-word command (a wrapper script's path) that runs ssh to the environment unattended,
	/// or null when none can be written here, in which case jobs get the inline command.
	/// </summary>
	string? PrepareSshCommand(ProjectEnvironment environment);
}

/// <summary>
/// Reaches environments the way jobs do, from this machine. Server environments use one key that
/// VibeSwarm creates in its own data directory (never in a checkout); the user adds its public
/// half to each server, so no secret is typed in or sent anywhere. Each job gets a small wrapper
/// script per server that runs ssh with that key and options that never wait on a prompt.
/// </summary>
public sealed class EnvironmentAccessService : IEnvironmentAccessService, IServerEnvironmentSsh
{
	public const string HttpClientName = "EnvironmentCheck";
	private const string KeyFileName = "id_ed25519";
	private static readonly TimeSpan SshCheckTimeout = TimeSpan.FromSeconds(30);
	private static readonly TimeSpan TcpCheckTimeout = TimeSpan.FromSeconds(8);

	private static readonly Dictionary<string, int> DefaultPorts = new(StringComparer.OrdinalIgnoreCase)
	{
		["mysql"] = 3306,
		["mariadb"] = 3306,
		["postgres"] = 5432,
		["postgresql"] = 5432,
		["redis"] = 6379,
		["rediss"] = 6379,
		["mongodb"] = 27017,
		["sqlserver"] = 1433,
		["mssql"] = 1433,
		["amqp"] = 5672,
		["smtp"] = 25,
	};

	private readonly string _directory;
	private readonly IHttpClientFactory? _httpClientFactory;
	private readonly ILogger<EnvironmentAccessService>? _logger;
	private readonly SemaphoreSlim _keyLock = new(1, 1);

	public EnvironmentAccessService(IHttpClientFactory? httpClientFactory = null, ILogger<EnvironmentAccessService>? logger = null)
		: this(DefaultDirectory, httpClientFactory, logger)
	{
	}

	public EnvironmentAccessService(string directory, IHttpClientFactory? httpClientFactory = null, ILogger<EnvironmentAccessService>? logger = null)
	{
		_directory = directory;
		_httpClientFactory = httpClientFactory;
		_logger = logger;
	}

	public static string DefaultDirectory => Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
		"VibeSwarm",
		"ssh");

	public string PrivateKeyPath => Path.Combine(_directory, KeyFileName);

	private string PublicKeyPath => PrivateKeyPath + ".pub";

	public async Task<EnvironmentSshKey> GetSshKeyAsync(CancellationToken cancellationToken = default)
	{
		return new EnvironmentSshKey { PublicKey = await ReadPublicKeyAsync(cancellationToken) };
	}

	public async Task<EnvironmentSshKey> CreateSshKeyAsync(CancellationToken cancellationToken = default)
	{
		await _keyLock.WaitAsync(cancellationToken);
		try
		{
			var existing = await ReadPublicKeyAsync(cancellationToken);
			if (existing != null)
			{
				return new EnvironmentSshKey { PublicKey = existing };
			}

			CreatePrivateDirectory(_directory);
			var comment = $"vibeswarm@{Environment.MachineName}";
			var result = await RunAsync(
				"ssh-keygen",
				["-q", "-t", "ed25519", "-N", "", "-C", comment, "-f", PrivateKeyPath],
				TimeSpan.FromSeconds(30),
				cancellationToken);
			if (result.ExitCode != 0)
			{
				return new EnvironmentSshKey { Error = result.NotFound ? "ssh-keygen isn't installed on this machine." : $"Couldn't create the key: {LastLine(result.Error)}" };
			}

			return new EnvironmentSshKey { PublicKey = await ReadPublicKeyAsync(cancellationToken) };
		}
		finally
		{
			_keyLock.Release();
		}
	}

	public string? PrepareSshCommand(ProjectEnvironment environment)
	{
		if (OperatingSystem.IsWindows() || !ServerEnvironmentAddress.TryParse(environment.Url, out var address))
		{
			return null;
		}

		try
		{
			var scriptsDirectory = Path.Combine(_directory, "environments");
			CreatePrivateDirectory(_directory);
			Directory.CreateDirectory(scriptsDirectory);
			var scriptPath = Path.Combine(scriptsDirectory, environment.Id.ToString("N"));

			// Written to a temporary name and moved into place, so a job starting at the same
			// moment never runs a half-written script.
			var temporaryPath = $"{scriptPath}.{Guid.NewGuid():N}.tmp";
			File.WriteAllText(temporaryPath, BuildWrapperScript(address, File.Exists(PrivateKeyPath) ? PrivateKeyPath : null));
			File.SetUnixFileMode(temporaryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			File.Move(temporaryPath, scriptPath, overwrite: true);
			return scriptPath;
		}
		catch (Exception ex)
		{
			_logger?.LogWarning(ex, "Couldn't write the ssh wrapper for environment {EnvironmentName}; jobs get the inline command", environment.Name);
			return null;
		}
	}

	/// <summary>A POSIX shell script that runs ssh to the address unattended, passing on its own arguments.</summary>
	public static string BuildWrapperScript(ServerEnvironmentAddress address, string? identityFile)
	{
		var sb = new StringBuilder();
		sb.Append("#!/bin/sh\n");
		sb.Append("# Written by VibeSwarm before each job: ssh to a project environment, never waiting on a prompt.\n");
		sb.Append("exec ");
		sb.Append(address.BuildInlineCommand(identityFile));
		sb.Append(" \"$@\"\n");
		return sb.ToString();
	}

	public async Task<EnvironmentCheckResult> CheckAsync(EnvironmentCheckRequest request, CancellationToken cancellationToken = default)
	{
		var url = request.Url?.Trim() ?? string.Empty;
		if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
		{
			return Fail("Enter an absolute URL first.");
		}

		try
		{
			if (request.Type == EnvironmentType.Server)
			{
				return await CheckSshAsync(url, cancellationToken);
			}

			if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
			{
				return await CheckHttpAsync(uri, cancellationToken);
			}

			if (string.Equals(uri.Scheme, ServerEnvironmentAddress.Scheme, StringComparison.OrdinalIgnoreCase))
			{
				return await CheckSshAsync(url, cancellationToken);
			}

			return await CheckTcpAsync(uri, cancellationToken);
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			return Fail("No answer in time.");
		}
	}

	private async Task<EnvironmentCheckResult> CheckSshAsync(string url, CancellationToken cancellationToken)
	{
		if (!ServerEnvironmentAddress.TryParse(url, out var address))
		{
			return Fail("Use an ssh:// address, such as ssh://deploy@server.example.com or ssh://deploy@server.example.com:2222.");
		}

		var arguments = new List<string>(ServerEnvironmentAddress.NonInteractiveOptions);
		if (File.Exists(PrivateKeyPath))
		{
			arguments.Add("-i");
			arguments.Add(PrivateKeyPath);
		}

		arguments.AddRange(address.DestinationArguments);
		arguments.Add("echo \"$(id -un)@$(hostname)\"");

		var result = await RunAsync("ssh", arguments, SshCheckTimeout, cancellationToken);
		if (result.NotFound)
		{
			return Fail("ssh isn't installed on this machine.");
		}

		if (result.TimedOut)
		{
			return Fail($"{address.Host} didn't answer in time.");
		}

		if (result.ExitCode == 0)
		{
			var who = LastLine(result.Output);
			return new EnvironmentCheckResult
			{
				Success = true,
				Message = string.IsNullOrEmpty(who) ? $"Connected to {address.Host}." : $"Connected as {who}. Jobs can run commands there."
			};
		}

		return Fail(DescribeSshFailure(address, result.Error));
	}

	/// <summary>Turns ssh's error into what to do about it.</summary>
	public static string DescribeSshFailure(ServerEnvironmentAddress address, string? error)
	{
		var text = error ?? string.Empty;
		if (text.Contains("Permission denied", StringComparison.OrdinalIgnoreCase))
		{
			return $"{address.Host} refused this machine's key. Add the SSH key below to ~/.ssh/authorized_keys for {(address.User ?? "that user")} on the server.";
		}

		if (text.Contains("IDENTIFICATION HAS CHANGED", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("Host key verification failed", StringComparison.OrdinalIgnoreCase))
		{
			return $"{address.Host}'s host key doesn't match the one this machine saved. If the server was rebuilt, run ssh-keygen -R {address.Host} on this machine and check again.";
		}

		if (text.Contains("Could not resolve hostname", StringComparison.OrdinalIgnoreCase))
		{
			return $"Couldn't find {address.Host} from this machine.";
		}

		var lastLine = LastLine(text);
		return string.IsNullOrEmpty(lastLine) ? $"Couldn't connect to {address.Host}." : $"Couldn't connect: {lastLine}";
	}

	private async Task<EnvironmentCheckResult> CheckHttpAsync(Uri uri, CancellationToken cancellationToken)
	{
		using var client = _httpClientFactory?.CreateClient(HttpClientName) ?? new HttpClient();
		client.Timeout = TimeSpan.FromSeconds(15);
		try
		{
			using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
			var status = $"{(int)response.StatusCode} {response.ReasonPhrase}".Trim();
			return (int)response.StatusCode < 500
				? new EnvironmentCheckResult { Success = true, Message = $"Responded with {status}." }
				: Fail($"Responded with {status}.");
		}
		catch (HttpRequestException ex)
		{
			return Fail($"Couldn't reach it: {ex.Message}");
		}
		catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			return Fail("No answer in 15 seconds.");
		}
	}

	private static async Task<EnvironmentCheckResult> CheckTcpAsync(Uri uri, CancellationToken cancellationToken)
	{
		var host = uri.HostNameType == UriHostNameType.IPv6 ? uri.DnsSafeHost : uri.IdnHost;
		var port = uri.Port > 0 ? uri.Port : DefaultPorts.GetValueOrDefault(uri.Scheme);
		if (string.IsNullOrEmpty(host) || port <= 0)
		{
			return Fail("Add the port to the URL (host:port) to check it.");
		}

		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(TcpCheckTimeout);
		using var client = new TcpClient();
		try
		{
			await client.ConnectAsync(host, port, timeout.Token);
			return new EnvironmentCheckResult
			{
				Success = true,
				Message = $"{host}:{port} accepts connections from this machine."
			};
		}
		catch (Exception ex) when (ex is SocketException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
		{
			var reason = ex is SocketException socketException ? socketException.Message : "no answer in time";
			return Fail($"{host}:{port} doesn't accept connections from this machine ({reason}). Add a Server environment for a host that can reach it, and describe the route in its notes.");
		}
	}

	private async Task<string?> ReadPublicKeyAsync(CancellationToken cancellationToken)
	{
		if (!File.Exists(PublicKeyPath) || !File.Exists(PrivateKeyPath))
		{
			return null;
		}

		var text = (await File.ReadAllTextAsync(PublicKeyPath, cancellationToken)).Trim();
		return text.Length == 0 ? null : text;
	}

	private static void CreatePrivateDirectory(string path)
	{
		if (OperatingSystem.IsWindows())
		{
			Directory.CreateDirectory(path);
			return;
		}

		// ssh refuses a private key others can read, so the folder holding it is the user's alone.
		Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
	}

	private static EnvironmentCheckResult Fail(string message) => new() { Success = false, Message = message };

	private static string LastLine(string? text) =>
		(text ?? string.Empty)
			.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
			.LastOrDefault() ?? string.Empty;

	private sealed record ProcessResult(int ExitCode, string Output, string Error, bool TimedOut = false, bool NotFound = false);

	private static async Task<ProcessResult> RunAsync(string fileName, IEnumerable<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
	{
		var startInfo = new ProcessStartInfo(fileName)
		{
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			RedirectStandardInput = true,
			UseShellExecute = false,
			CreateNoWindow = true
		};
		foreach (var argument in arguments)
		{
			startInfo.ArgumentList.Add(argument);
		}

		using var process = new Process { StartInfo = startInfo };
		try
		{
			process.Start();
		}
		catch (System.ComponentModel.Win32Exception)
		{
			return new ProcessResult(-1, string.Empty, string.Empty, NotFound: true);
		}

		// Nothing to type: an empty stdin makes any prompt that slips through fail at once.
		process.StandardInput.Close();
		var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
		var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
		using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeoutSource.CancelAfter(timeout);
		try
		{
			await process.WaitForExitAsync(timeoutSource.Token);
		}
		catch (OperationCanceledException)
		{
			try
			{
				process.Kill(entireProcessTree: true);
			}
			catch (InvalidOperationException)
			{
			}

			cancellationToken.ThrowIfCancellationRequested();
			return new ProcessResult(-1, string.Empty, string.Empty, TimedOut: true);
		}

		return new ProcessResult(process.ExitCode, await outputTask, await errorTask);
	}
}
