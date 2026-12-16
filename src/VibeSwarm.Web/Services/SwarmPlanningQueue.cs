using System.Collections.Concurrent;

namespace VibeSwarm.Web.Services;

/// <summary>
/// Planning rounds swarms run in the background (a provider CLI planning the next changes can take
/// minutes), at most a couple at once, so ticks stay quick and other projects keep starting agents.
/// Also wakes the swarm loop early when something worth acting on happens, such as a new swarm.
/// </summary>
public sealed class SwarmPlanningQueue
{
	/// <summary>Planning rounds allowed at once across all swarms; each runs a provider CLI.</summary>
	internal const int MaxConcurrentRounds = 2;

	private readonly IServiceScopeFactory _scopes;
	private readonly ILogger<SwarmPlanningQueue> _logger;
	private readonly ConcurrentDictionary<Guid, Round> _rounds = new();
	private readonly SemaphoreSlim _slots = new(MaxConcurrentRounds, MaxConcurrentRounds);
	private readonly SemaphoreSlim _wake = new(0, 1);

	public SwarmPlanningQueue(IServiceScopeFactory scopes, ILogger<SwarmPlanningQueue> logger)
	{
		_scopes = scopes;
		_logger = logger;
	}

	private sealed record Round(Guid RunId, CancellationTokenSource Cancellation);

	/// <summary>Whether a round is planning (or waiting to plan) for this swarm project.</summary>
	public bool IsPlanning(Guid runProjectId) => _rounds.ContainsKey(runProjectId);

	/// <summary>Starts a round for the swarm project unless one is already going. False when one is.</summary>
	public bool TryStart(Guid runId, Guid runProjectId, Func<IServiceProvider, CancellationToken, Task> work)
	{
		var round = new Round(runId, new CancellationTokenSource());
		if (!_rounds.TryAdd(runProjectId, round))
		{
			round.Cancellation.Dispose();
			return false;
		}

		_ = Task.Run(async () =>
		{
			var token = round.Cancellation.Token;
			var holdsSlot = false;
			try
			{
				await _slots.WaitAsync(token);
				holdsSlot = true;
				using var scope = _scopes.CreateScope();
				await work(scope.ServiceProvider, token);
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested)
			{
			}
			catch (Exception ex)
			{
				_logger.LogWarning(ex, "A swarm planning round failed for swarm {RunId}", runId);
			}
			finally
			{
				if (holdsSlot)
				{
					_slots.Release();
				}

				_rounds.TryRemove(new KeyValuePair<Guid, Round>(runProjectId, round));
				round.Cancellation.Dispose();
				Wake();
			}
		});

		return true;
	}

	/// <summary>Cancels every planning round of a swarm, for a stop or a pause.</summary>
	public void CancelRun(Guid runId)
	{
		foreach (var (_, round) in _rounds.Where(entry => entry.Value.RunId == runId))
		{
			try
			{
				round.Cancellation.Cancel();
			}
			catch (ObjectDisposedException)
			{
			}
		}
	}

	/// <summary>Asks the swarm loop to tick now rather than at its next interval.</summary>
	public void Wake()
	{
		try
		{
			_wake.Release();
		}
		catch (SemaphoreFullException)
		{
			// Already woken.
		}
	}

	/// <summary>Waits for a wake-up or the interval, whichever comes first.</summary>
	internal async Task WaitAsync(TimeSpan interval, CancellationToken cancellationToken)
	{
		try
		{
			await _wake.WaitAsync(interval, cancellationToken);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
	}
}
