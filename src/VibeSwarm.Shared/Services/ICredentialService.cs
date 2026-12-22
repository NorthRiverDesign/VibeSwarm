using VibeSwarm.Shared.Data;

namespace VibeSwarm.Shared.Services;

/// <summary>
/// Saved logins for outside services that jobs may use (see <see cref="Credential"/>). Reads never
/// return a password, 2FA key or token, only whether one is saved.
/// </summary>
public interface ICredentialService
{
	Task<List<Credential>> GetAllAsync(CancellationToken cancellationToken = default);

	Task<Credential?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

	Task<Credential> CreateAsync(Credential credential, CancellationToken cancellationToken = default);

	/// <summary>Saves the credential. A blank password, 2FA key or token keeps the saved one unless asked to clear it.</summary>
	Task<Credential> UpdateAsync(Credential credential, CancellationToken cancellationToken = default);

	Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}
