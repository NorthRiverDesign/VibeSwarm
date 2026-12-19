using VibeSwarm.Shared.Data;

namespace VibeSwarm.Shared.Services;

/// <summary>
/// What the provider CLIs have said about themselves: retired features and refused options.
/// </summary>
public interface IProviderNoticeService
{
	/// <summary>Notices nobody has dismissed, newest first.</summary>
	Task<IReadOnlyList<ProviderNotice>> GetActiveAsync(CancellationToken cancellationToken = default);

	/// <summary>Hides a notice. It stays hidden when it is seen again.</summary>
	Task DismissAsync(Guid id, CancellationToken cancellationToken = default);
}
