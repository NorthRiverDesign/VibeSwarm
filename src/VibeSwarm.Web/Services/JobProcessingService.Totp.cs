using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Web.Services;

/// <summary>
/// A run's 2FA code commands: each enabled login with an authenticator key gets
/// APP_&lt;NAME&gt;_TOTP, which asks VibeSwarm for the current code. The key never leaves VibeSwarm,
/// so a job can get past an admin login's 2FA without the agent ever seeing the key.
/// </summary>
public partial class JobProcessingService
{
	/// <summary>
	/// Sets each enabled login's <see cref="ProjectEnvironment.TotpCommand"/> when its key decodes and
	/// the run can reach VibeSwarm, and takes the decrypted keys off the environments either way.
	/// </summary>
	private void PrepareTotpCommands(Job job)
	{
		var environments = job.Project?.Environments ?? [];
		var keys = new Dictionary<Guid, TotpKey>();
		var withKeys = ProjectEnvironmentVariables.GetEnabled(environments)
			.Where(environment => ProjectEnvironment.SupportsLogin(environment.Type) && !string.IsNullOrWhiteSpace(environment.TotpSecret))
			.ToList();
		foreach (var environment in withKeys)
		{
			if (TotpCode.TryParse(environment.TotpSecret, out var key))
			{
				keys[environment.Id] = key;
			}
			else
			{
				_logger.LogWarning("The 2FA key saved for environment {Environment} isn't an authenticator key; job {JobId} gets no code for it", environment.Name, job.Id);
			}
		}

		foreach (var environment in environments)
		{
			environment.TotpSecret = null;
			environment.TotpCommand = null;
		}

		if (keys.Count == 0)
		{
			return;
		}

		using var scope = _scopeFactory.CreateScope();
		var sessions = scope.ServiceProvider.GetService<JobTotpSessions>();
		var baseUrl = JobHelperCommand.FindLoopbackBaseUrl(scope.ServiceProvider.GetService<IServer>());
		if (sessions == null || baseUrl == null || !JobHelperCommand.IsCurlAvailable())
		{
			_logger.LogInformation("Job {JobId} runs without 2FA codes: VibeSwarm's address or curl is not available", job.Id);
			return;
		}

		var token = JobHelperCommand.NewToken();
		var commands = new Dictionary<Guid, string>();
		try
		{
			foreach (var environmentId in keys.Keys)
			{
				commands[environmentId] = JobTotpCommand.WriteScript(job.Id, environmentId, baseUrl, token);
			}
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			_logger.LogWarning(ex, "Could not write the 2FA code commands for job {JobId}; it runs without them", job.Id);
			return;
		}

		sessions.Register(new JobTotpSession { JobId = job.Id, Token = token, Keys = keys });
		foreach (var environment in withKeys)
		{
			if (commands.TryGetValue(environment.Id, out var command))
			{
				environment.TotpCommand = command;
			}
		}
	}

	/// <summary>Ends the run's 2FA codes. Its commands go with its helper directory.</summary>
	private void EndTotpCommands(Guid jobId)
	{
		try
		{
			using var scope = _scopeFactory.CreateScope();
			scope.ServiceProvider.GetService<JobTotpSessions>()?.Remove(jobId);
		}
		catch (ObjectDisposedException)
		{
		}
	}
}
