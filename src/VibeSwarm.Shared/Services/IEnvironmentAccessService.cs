using VibeSwarm.Shared.Data;

namespace VibeSwarm.Shared.Services;

/// <summary>
/// Checks, from the machine jobs run on, that an environment answers the way a job would reach
/// it, and manages the SSH key jobs use for Server environments. Only the public half of the key
/// ever leaves the machine.
/// </summary>
public interface IEnvironmentAccessService
{
	Task<EnvironmentCheckResult> CheckAsync(EnvironmentCheckRequest request, CancellationToken cancellationToken = default);

	Task<EnvironmentSshKey> GetSshKeyAsync(CancellationToken cancellationToken = default);

	/// <summary>Creates the key when there is none yet; an existing key is kept.</summary>
	Task<EnvironmentSshKey> CreateSshKeyAsync(CancellationToken cancellationToken = default);
}

public sealed class EnvironmentCheckRequest
{
	public EnvironmentType Type { get; set; }

	public string Url { get; set; } = string.Empty;
}

public sealed class EnvironmentCheckResult
{
	public bool Success { get; set; }

	public string Message { get; set; } = string.Empty;
}

public sealed class EnvironmentSshKey
{
	/// <summary>The public key line to add to a server's ~/.ssh/authorized_keys, or null before one exists.</summary>
	public string? PublicKey { get; set; }

	public string? Error { get; set; }
}
