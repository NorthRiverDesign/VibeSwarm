using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VibeSwarm.Shared.Data;

namespace VibeSwarm.Web.Services;

/// <summary>
/// A run's saved credentials: the logins for outside services its job or project was given. They
/// reach the agent as CRED_* shell variables, as Playwright MCP secrets filled in by name, and as
/// 2FA code commands, and the prompt names them without their passwords or tokens.
/// </summary>
public partial class JobProcessingService
{
	private const int MaxCredentialNamesLength = 1000;

	/// <summary>The job's credentials, decrypted; none when they can't be read, so the job still runs.</summary>
	private async Task<IReadOnlyList<Credential>> LoadRunCredentialsAsync(Job job, CancellationToken cancellationToken)
	{
		try
		{
			using var scope = _scopeFactory.CreateScope();
			var source = scope.ServiceProvider.GetService<IJobCredentialSource>();
			if (source == null)
			{
				return [];
			}

			var credentials = await source.GetForRunAsync(job, cancellationToken);
			if (credentials.Count > 0)
			{
				_logger.LogInformation("Job {JobId} is given credentials: {Credentials}", job.Id, string.Join(", ", credentials.Select(credential => credential.Name)));
			}

			return credentials;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			_logger.LogWarning(ex, "Could not load the credentials for job {JobId}; it runs without them", job.Id);
			return [];
		}
	}

	/// <summary>Writes the run's Playwright secrets; null when there are none or the file can't be written.</summary>
	private string? WriteBrowserSecrets(Job job)
	{
		if (job.RunCredentials.Count == 0)
		{
			return null;
		}

		try
		{
			return JobBrowserSecrets.Write(job.Id, job.RunCredentials);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			foreach (var credential in job.RunCredentials)
			{
				credential.BrowserSecretNames = [];
			}

			_logger.LogWarning(ex, "Could not write the browser secrets for job {JobId}; it signs in from its variables instead", job.Id);
			return null;
		}
	}

	/// <summary>
	/// Deletes the browser secrets a crashed or killed run left on disk. Called at startup, before
	/// this instance starts any run, so none of its own jobs is using one. Only jobs in this
	/// instance's database are touched: another instance on the machine, such as a scratch copy
	/// with a database of its own, keeps its running jobs' files.
	/// </summary>
	private async Task RemoveLeftoverBrowserSecretsAsync(CancellationToken cancellationToken)
	{
		try
		{
			var leftovers = JobBrowserSecrets.FindAll();
			if (leftovers.Count == 0)
			{
				return;
			}

			using var scope = _scopeFactory.CreateScope();
			var dbContext = scope.ServiceProvider.GetRequiredService<VibeSwarmDbContext>();
			var jobIds = leftovers.Keys.ToList();
			var ownJobIds = await dbContext.Jobs
				.AsNoTracking()
				.Where(job => jobIds.Contains(job.Id))
				.Select(job => job.Id)
				.ToListAsync(cancellationToken);
			foreach (var jobId in ownJobIds)
			{
				File.Delete(leftovers[jobId]);
			}

			if (ownJobIds.Count > 0)
			{
				_logger.LogInformation("Removed browser secrets left by {Count} run(s) that ended without cleaning up", ownJobIds.Count);
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			_logger.LogWarning(ex, "Could not remove leftover browser secrets");
		}
	}

	/// <summary>The credentials' names for the job's record, or null when it was given none.</summary>
	internal static string? DescribeRunCredentials(IReadOnlyList<Credential> credentials)
	{
		if (credentials.Count == 0)
		{
			return null;
		}

		var names = string.Join(", ", credentials.Select(credential => credential.Name));
		return names.Length <= MaxCredentialNamesLength ? names : names[..(MaxCredentialNamesLength - 1)] + "…";
	}

	/// <summary>The environments' variables with the credentials' added; null when there are neither.</summary>
	internal static Dictionary<string, string>? MergeEnvironmentVariables(Dictionary<string, string>? environmentVariables, Dictionary<string, string>? credentialVariables)
	{
		if (credentialVariables == null || credentialVariables.Count == 0)
		{
			return environmentVariables;
		}

		var merged = environmentVariables == null
			? new Dictionary<string, string>(StringComparer.Ordinal)
			: new Dictionary<string, string>(environmentVariables, StringComparer.Ordinal);
		foreach (var (name, value) in credentialVariables)
		{
			merged[name] = value;
		}

		return merged;
	}
}
