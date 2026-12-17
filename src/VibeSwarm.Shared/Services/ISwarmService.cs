using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;

namespace VibeSwarm.Shared.Services;

/// <summary>
/// Swarms: many small agents working through approved ideas across one or more projects at once,
/// held to a budget, plus the fleet overview the owner steers them from.
/// </summary>
public interface ISwarmService
{
	Task<SwarmOverview> GetOverviewAsync(CancellationToken cancellationToken = default);

	Task<SwarmRun?> GetAsync(Guid runId, CancellationToken cancellationToken = default);

	/// <summary>The run page: every agent with what it did, what comes next, and the run's log.</summary>
	Task<SwarmRunDetail?> GetDetailAsync(Guid runId, CancellationToken cancellationToken = default);

	Task<SwarmRun> StartAsync(SwarmRunRequest request, CancellationToken cancellationToken = default);

	/// <summary>Starts no new agents until resumed. Agents already working finish.</summary>
	Task PauseAsync(Guid runId, CancellationToken cancellationToken = default);

	Task ResumeAsync(Guid runId, CancellationToken cancellationToken = default);

	/// <summary>
	/// Starts no new agents and cancels the ones still queued, whose ideas go back to the backlog.
	/// Agents already working finish their work, unless <paramref name="now"/> cancels them too.
	/// </summary>
	Task StopAsync(Guid runId, bool now = false, CancellationToken cancellationToken = default);

	/// <summary>Stops every active swarm, as <see cref="StopAsync"/> does.</summary>
	Task<int> StopAllAsync(bool now = false, CancellationToken cancellationToken = default);
}
