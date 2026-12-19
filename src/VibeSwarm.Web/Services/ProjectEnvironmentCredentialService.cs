using Microsoft.AspNetCore.DataProtection;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Web.Services;

public interface IProjectEnvironmentCredentialService
{
	void PrepareForStorage(Project project, IReadOnlyCollection<ProjectEnvironment>? existingEnvironments = null);
	void PopulateForEditing(Project? project);
	void PopulateForExecution(Project? project);
	Dictionary<string, string>? BuildJobEnvironmentVariables(Project? project);
}

public class ProjectEnvironmentCredentialService : IProjectEnvironmentCredentialService
{
	private const string ProtectionPurpose = "VibeSwarm.ProjectEnvironmentCredentials.v1";
	private readonly IDataProtector _protector;
	private readonly IServerEnvironmentSsh? _serverSsh;

	public ProjectEnvironmentCredentialService(IDataProtectionProvider dataProtectionProvider, IServerEnvironmentSsh? serverSsh = null)
	{
		_protector = dataProtectionProvider.CreateProtector(ProtectionPurpose);
		_serverSsh = serverSsh;
	}

	public void PrepareForStorage(Project project, IReadOnlyCollection<ProjectEnvironment>? existingEnvironments = null)
	{
		foreach (var environment in project.Environments)
		{
			var existingEnvironment = existingEnvironments?.FirstOrDefault(item => item.Id == environment.Id);
			PrepareForStorage(environment, existingEnvironment);
		}
	}

	public void PopulateForEditing(Project? project)
	{
		if (project == null)
		{
			return;
		}

		foreach (var environment in project.Environments)
		{
			if (!ProjectEnvironment.SupportsLogin(environment.Type))
			{
				environment.Username = null;
				environment.Password = null;
				environment.TotpSecret = null;
				environment.HasTotpSecret = false;
				continue;
			}

			environment.Username = Unprotect(environment.UsernameCiphertext, environment, "username");
			environment.Password = null;
			environment.TotpSecret = null;
			environment.HasTotpSecret = !string.IsNullOrEmpty(environment.TotpSecretCiphertext);
		}
	}

	public void PopulateForExecution(Project? project)
	{
		if (project == null)
		{
			return;
		}

		foreach (var environment in project.Environments)
		{
			if (!ProjectEnvironment.SupportsLogin(environment.Type))
			{
				environment.Username = null;
				environment.Password = null;
				environment.TotpSecret = null;
				continue;
			}

			environment.Username = Unprotect(environment.UsernameCiphertext, environment, "username");
			environment.Password = Unprotect(environment.PasswordCiphertext, environment, "password");
			environment.TotpSecret = Unprotect(environment.TotpSecretCiphertext, environment, "2FA");
		}
	}

	private void PrepareForStorage(ProjectEnvironment environment, ProjectEnvironment? existingEnvironment)
	{
		if (!ProjectEnvironment.SupportsLogin(environment.Type))
		{
			ClearCredentials(environment);
			return;
		}

		environment.Username = string.IsNullOrWhiteSpace(environment.Username)
			? null
			: environment.Username.Trim();
		environment.Password = string.IsNullOrEmpty(environment.Password)
			? null
			: environment.Password;

		var hasUsername = !string.IsNullOrWhiteSpace(environment.Username);
		var hasPassword = !string.IsNullOrEmpty(environment.Password);

		environment.UsernameCiphertext = hasUsername
			? _protector.Protect(environment.Username!)
			: null;

		PrepareTotpSecretForStorage(environment, existingEnvironment);

		if (hasPassword)
		{
			environment.PasswordCiphertext = _protector.Protect(environment.Password!);
			environment.Password = null;
			return;
		}

		if (!environment.ClearPassword && !string.IsNullOrEmpty(existingEnvironment?.PasswordCiphertext))
		{
			environment.PasswordCiphertext = existingEnvironment.PasswordCiphertext;
			return;
		}

		environment.PasswordCiphertext = null;
		environment.Password = null;
	}

	/// <summary>
	/// Encrypts a newly typed 2FA key; a blank one keeps the saved key unless asked to clear it.
	/// </summary>
	private void PrepareTotpSecretForStorage(ProjectEnvironment environment, ProjectEnvironment? existingEnvironment)
	{
		var secret = environment.TotpSecret?.Trim();
		environment.TotpSecret = null;
		if (!string.IsNullOrEmpty(secret))
		{
			environment.TotpSecretCiphertext = _protector.Protect(secret);
		}
		else if (!environment.ClearTotpSecret && !string.IsNullOrEmpty(existingEnvironment?.TotpSecretCiphertext))
		{
			environment.TotpSecretCiphertext = existingEnvironment.TotpSecretCiphertext;
		}
		else
		{
			environment.TotpSecretCiphertext = null;
		}

		environment.HasTotpSecret = environment.TotpSecretCiphertext != null;
	}

	private static void ClearCredentials(ProjectEnvironment environment)
	{
		environment.Username = null;
		environment.Password = null;
		environment.UsernameCiphertext = null;
		environment.PasswordCiphertext = null;
		environment.TotpSecret = null;
		environment.TotpSecretCiphertext = null;
		environment.HasTotpSecret = false;
	}

	/// <summary>
	/// Builds environment variables from the project's enabled environments so that CLI providers
	/// can discover and interact with the running app. Must be called after PopulateForExecution
	/// so that credentials are already decrypted on the environment objects. A server's ssh
	/// command is a wrapper script written for this run, so it always uses the current key.
	/// </summary>
	public Dictionary<string, string>? BuildJobEnvironmentVariables(Project? project)
	{
		return ProjectEnvironmentVariables.Build(project, _serverSsh == null ? null : _serverSsh.PrepareSshCommand);
	}

	private string? Unprotect(string? ciphertext, ProjectEnvironment environment, string fieldName)
	{
		if (string.IsNullOrEmpty(ciphertext))
		{
			return null;
		}

		try
		{
			return _protector.Unprotect(ciphertext);
		}
		catch (Exception ex)
		{
			throw new InvalidOperationException($"Stored {fieldName} credentials for environment '{environment.Name}' could not be decrypted.", ex);
		}
	}
}
