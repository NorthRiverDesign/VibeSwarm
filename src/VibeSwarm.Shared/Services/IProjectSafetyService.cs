using VibeSwarm.Shared.Models;

namespace VibeSwarm.Shared.Services;

/// <summary>Whether a project's code may run on this machine, and what the malware scan found in it.</summary>
public interface IProjectSafetyService
{
	Task<ProjectSafetyStatus?> GetStatusAsync(Guid projectId, CancellationToken cancellationToken = default);

	Task<ProjectSafetyStatus?> ScanAsync(Guid projectId, CancellationToken cancellationToken = default);

	/// <summary>Allows findings the user has looked at, and lets waiting jobs start.</summary>
	Task<ProjectSafetyStatus?> AllowAsync(Guid projectId, IReadOnlyCollection<string> fingerprints, CancellationToken cancellationToken = default);

	/// <summary>Asks a model what the findings do. Its answer informs the user and changes nothing else.</summary>
	Task<ProjectSafetyStatus?> ReviewAsync(Guid projectId, CancellationToken cancellationToken = default);

	/// <summary>Records which projects are the user's own code. The others stay protected.</summary>
	Task SetTrustAsync(IReadOnlyCollection<ProjectTrustChoice> choices, CancellationToken cancellationToken = default);
}
