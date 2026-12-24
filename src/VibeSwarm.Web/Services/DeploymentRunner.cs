using System.Collections.Concurrent;

namespace VibeSwarm.Web.Services;

/// <summary>
/// Runs the deploys started from the Deployments page, one after another and apart from the request
/// that started them. One at a time, because each fetches, merges and pushes on the same machine the jobs run on.
/// </summary>
public sealed class DeploymentRunner
{
	private readonly ConcurrentDictionary<Guid, byte> _waiting = new();
	private readonly SemaphoreSlim _turn = new(1, 1);
	private readonly IServiceScopeFactory _scopeFactory;
	private readonly IHostApplicationLifetime _lifetime;
	private readonly ILogger<DeploymentRunner> _logger;

	public DeploymentRunner(IServiceScopeFactory scopeFactory, IHostApplicationLifetime lifetime, ILogger<DeploymentRunner> logger)
	{
		_scopeFactory = scopeFactory;
		_lifetime = lifetime;
		_logger = logger;
	}

	/// <summary>Whether a started deploy of the project hasn't finished yet.</summary>
	public bool IsWaiting(Guid projectId) => _waiting.ContainsKey(projectId);

	/// <summary>Starts the deploys, leaving out projects whose deploy is already waiting. The task ends with the last of them.</summary>
	public Task Start(IEnumerable<Guid> projectIds)
	{
		var added = projectIds.Where(projectId => _waiting.TryAdd(projectId, 0)).ToList();
		return added.Count == 0 ? Task.CompletedTask : Task.Run(() => RunAsync(added, _lifetime.ApplicationStopping));
	}

	private async Task RunAsync(IReadOnlyList<Guid> projectIds, CancellationToken cancellationToken)
	{
		try
		{
			foreach (var projectId in projectIds)
			{
				await _turn.WaitAsync(cancellationToken);
				try
				{
					using var scope = _scopeFactory.CreateScope();
					await scope.ServiceProvider.GetRequiredService<ProjectReleaseService>().DeployInTurnAsync(projectId, automatic: false, cancellationToken);
				}
				catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
				{
					_logger.LogError(ex, "Deploying project {ProjectId} failed", projectId);
				}
				finally
				{
					_turn.Release();
					_waiting.TryRemove(projectId, out _);
				}
			}
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			_logger.LogInformation("Stopped deploying because VibeSwarm is shutting down");
		}
		finally
		{
			foreach (var projectId in projectIds)
			{
				_waiting.TryRemove(projectId, out _);
			}
		}
	}
}
