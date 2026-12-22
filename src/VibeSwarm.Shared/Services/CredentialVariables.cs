using VibeSwarm.Shared.Data;

namespace VibeSwarm.Shared.Services;

/// <summary>
/// The shell variables a job gets for each saved credential it is given: CRED_&lt;NAME&gt;_URL,
/// _USERNAME, _PASSWORD and _TOKEN, and _TOTP for a login with a 2FA key (a command printing the
/// current code). The password and token also go to Playwright MCP as secrets of the same names,
/// so the agent can fill a sign-in form without the value passing through it. The job prompt
/// names them, so names and values both come from here. Secrets must already be decrypted.
/// </summary>
public static class CredentialVariables
{
	public const string Prefix = "CRED_";

	/// <summary>The variable-name prefix for a credential: "Laravel Forge" becomes CRED_LARAVEL_FORGE.</summary>
	public static string GetPrefix(string? credentialName) => Prefix + ProjectEnvironmentVariables.SanitizeName(credentialName);

	public static string GetPasswordVariableName(Credential credential) => $"{GetPrefix(credential.Name)}_PASSWORD";

	public static string GetTokenVariableName(Credential credential) => $"{GetPrefix(credential.Name)}_TOKEN";

	/// <summary>
	/// The variable holding the command that prints the login's current 2FA code, or null when
	/// the run has no such command for this credential.
	/// </summary>
	public static string? GetTotpVariableName(Credential credential) =>
		string.IsNullOrWhiteSpace(credential.TotpCommand) ? null : $"{GetPrefix(credential.Name)}_TOTP";

	/// <summary>
	/// The variables this credential sets, in URL, username, password, token, 2FA code command order.
	/// </summary>
	public static List<KeyValuePair<string, string>> GetVariables(Credential credential)
	{
		var prefix = GetPrefix(credential.Name);
		var variables = new List<KeyValuePair<string, string>>(5);
		if (!string.IsNullOrWhiteSpace(credential.Url))
		{
			variables.Add(new($"{prefix}_URL", credential.Url.Trim()));
		}

		if (!string.IsNullOrWhiteSpace(credential.Username))
		{
			variables.Add(new($"{prefix}_USERNAME", credential.Username));
		}

		variables.AddRange(GetSecrets(credential));

		var totpVariableName = GetTotpVariableName(credential);
		if (totpVariableName != null)
		{
			variables.Add(new(totpVariableName, credential.TotpCommand!));
		}

		return variables;
	}

	/// <summary>The credential's password and API token, by variable name: what a page must never show.</summary>
	public static List<KeyValuePair<string, string>> GetSecrets(Credential credential)
	{
		var secrets = new List<KeyValuePair<string, string>>(2);
		if (!string.IsNullOrEmpty(credential.Password))
		{
			secrets.Add(new(GetPasswordVariableName(credential), credential.Password));
		}

		if (!string.IsNullOrEmpty(credential.ApiToken))
		{
			secrets.Add(new(GetTokenVariableName(credential), credential.ApiToken));
		}

		return secrets;
	}

	/// <summary>Every variable for the given credentials, or null when there are none.</summary>
	public static Dictionary<string, string>? Build(IEnumerable<Credential>? credentials)
	{
		var variables = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var credential in credentials ?? [])
		{
			foreach (var variable in GetVariables(credential))
			{
				variables[variable.Key] = variable.Value;
			}
		}

		return variables.Count > 0 ? variables : null;
	}
}
