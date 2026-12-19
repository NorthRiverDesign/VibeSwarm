namespace VibeSwarm.Web.Services;

/// <summary>Ticks every active swarm, every few seconds or as soon as something wakes it.</summary>
public sealed class SwarmBackgroundService : BackgroundService
{
	private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

	private readonly IServiceScopeFactory _scopes;
	private readonly SwarmPlanningQueue _queue;
	private readonly ILogger<SwarmBackgroundService> _logger;

	public SwarmBackgroundService(IServiceScopeFactory scopes, SwarmPlanningQueue queue, ILogger<SwarmBackgroundService> logger)
	{
		_scopes = scopes;
		_queue = queue;
		_logger = logger;
	}

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		try
		{
			// Let the job queue recover interrupted jobs first.
			await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
			while (!stoppingToken.IsCancellationRequested)
			{
				await TickAllAsync(stoppingToken);
				await _queue.WaitAsync(Interval, stoppingToken);
			}
		}
		catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
		{
		}
	}

	private async Task TickAllAsync(CancellationToken cancellationToken)
	{
		List<Guid> runIds;
		try
		{
			using var scope = _scopes.CreateScope();
			runIds = await scope.ServiceProvider.GetRequiredService<SwarmService>().GetActiveRunIdsAsync(cancellationToken);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			_logger.LogError(ex, "Couldn't list active swarms");
			return;
		}

		foreach (var runId in runIds)
		{
			try
			{
				// A scope per swarm, so one swarm's tracked state never leaks into the next.
				using var scope = _scopes.CreateScope();
				await scope.ServiceProvider.GetRequiredService<SwarmService>().TickAsync(runId, cancellationToken);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				_logger.LogError(ex, "Error ticking swarm {RunId}", runId);
			}
		}
	}
}
