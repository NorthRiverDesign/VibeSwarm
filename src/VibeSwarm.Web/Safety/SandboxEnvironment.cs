using VibeSwarm.Shared.Providers;

namespace VibeSwarm.Web.Safety;

/// <summary>
/// What a sandboxed process inherits. VibeSwarm's own environment holds its database connection,
/// the admin password and whatever else the service was started with, so only names known to be
/// needed go through.
/// </summary>
internal static class SandboxEnvironment
{
	private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
	{
		"PATH", "HOME", "USER", "LOGNAME", "SHELL", "LANG", "LANGUAGE", "TZ", "TERM", "COLORTERM", "NO_COLOR", "CI",
		"HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY",
		"SSL_CERT_FILE", "SSL_CERT_DIR", "NODE_EXTRA_CA_CERTS", "REQUESTS_CA_BUNDLE", "CURL_CA_BUNDLE",
		"DOTNET_ROOT", "DOTNET_NOLOGO", "DOTNET_CLI_TELEMETRY_OPTOUT", "JAVA_HOME", "GOROOT", "VOLTA_HOME", "NVM_DIR"
	};

	/// <param name="keep">Names VibeSwarm set for this process itself, such as a job's credentials.</param>
	public static void Filter(IDictionary<string, string?> environment, ProviderType? provider, IReadOnlyCollection<string> keep)
	{
		var bedrock = provider == ProviderType.Claude && environment.ContainsKey("CLAUDE_CODE_USE_BEDROCK");
		var vertex = provider == ProviderType.Claude && environment.ContainsKey("CLAUDE_CODE_USE_VERTEX");
		foreach (var name in environment.Keys.ToList())
		{
			var allowed = Names.Contains(name)
				|| name.StartsWith("LC_", StringComparison.Ordinal)
				|| keep.Contains(name)
				|| BelongsTo(provider, name)
				|| (bedrock && name.StartsWith("AWS_", StringComparison.Ordinal))
				|| (vertex && (name.StartsWith("GOOGLE_", StringComparison.Ordinal) || name.StartsWith("CLOUD_ML_", StringComparison.Ordinal)));
			if (!allowed)
			{
				environment.Remove(name);
			}
		}
	}

	private static bool BelongsTo(ProviderType? provider, string name) => provider switch
	{
		ProviderType.Claude => name.StartsWith("ANTHROPIC_", StringComparison.Ordinal)
			|| name.StartsWith("CLAUDE_", StringComparison.Ordinal)
			|| name is "DISABLE_UPDATES" or "ENABLE_CLAUDEAI_MCP_SERVERS",
		ProviderType.Copilot => name.StartsWith("COPILOT_", StringComparison.Ordinal)
			|| name is "GH_TOKEN" or "GITHUB_TOKEN" or "GH_HOST",
		// OpenCode signs in to each model provider with that provider's own key.
		ProviderType.OpenCode => name.StartsWith("OPENCODE_", StringComparison.Ordinal)
			|| name.EndsWith("_API_KEY", StringComparison.Ordinal)
			|| name is "XDG_CONFIG_HOME" or "XDG_DATA_HOME" or "XDG_STATE_HOME",
		_ => false
	};
}
