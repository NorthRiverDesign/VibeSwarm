namespace VibeSwarm.Web.Services;

/// <summary>Looks for projects whose automatic deploy is due (see <see cref="AutoDeployProcessor"/>).</summary>
public sealed class AutoDeployBackgroundService : BackgroundService
{
	private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);
	private readonly IServiceScopeFactory _scopeFactory;
	private readonly ILogger<AutoDeployBackgroundService> _logger;

	public AutoDeployBackgroundService(IServiceScopeFactory scopeFactory, ILogger<AutoDeployBackgroundService> logger)
	{
		_scopeFactory = scopeFactory;
		_logger = logger;
	}

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		using var timer = new PeriodicTimer(PollInterval);
		try
		{
			// Waits first: right after a start, jobs the restart interrupted are still being picked up again.
			while (await timer.WaitForNextTickAsync(stoppingToken))
			{
				try
				{
					using var scope = _scopeFactory.CreateScope();
					await scope.ServiceProvider.GetRequiredService<AutoDeployProcessor>().DeployDueProjectsAsync(stoppingToken);
				}
				catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
				{
					_logger.LogError(ex, "Error running automatic deploys");
				}
			}
		}
		catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
		{
		}
	}
}
