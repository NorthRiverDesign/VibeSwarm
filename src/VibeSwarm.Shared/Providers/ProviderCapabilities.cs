namespace VibeSwarm.Shared.Providers;

/// <summary>
/// Defines the capabilities and supported connection modes for each provider type.
/// Claude and Copilot support CLI and SDK modes. OpenCode supports CLI and REST.
/// </summary>
public static class ProviderCapabilities
{
	/// <summary>
	/// Gets the supported connection modes for a provider type.
	/// </summary>
	public static IReadOnlyList<ProviderConnectionMode> GetSupportedModes(ProviderType providerType) => providerType switch
	{
		ProviderType.OpenCode => [ProviderConnectionMode.CLI, ProviderConnectionMode.REST],
		ProviderType.Claude => [ProviderConnectionMode.CLI, ProviderConnectionMode.SDK],
		ProviderType.Copilot => [ProviderConnectionMode.CLI, ProviderConnectionMode.SDK],
		_ => [ProviderConnectionMode.CLI]
	};

	/// <summary>
	/// Gets the default connection mode for a provider type.
	/// </summary>
	public static ProviderConnectionMode GetDefaultMode(ProviderType providerType) => providerType switch
	{
		ProviderType.OpenCode => ProviderConnectionMode.CLI,
		ProviderType.Claude => ProviderConnectionMode.CLI,
		ProviderType.Copilot => ProviderConnectionMode.CLI,
		_ => ProviderConnectionMode.CLI
	};

	/// <summary>
	/// Checks if a provider type supports a specific connection mode.
	/// </summary>
	public static bool SupportsMode(ProviderType providerType, ProviderConnectionMode mode)
		=> GetSupportedModes(providerType).Contains(mode);

	/// <summary>
	/// Gets a user-friendly description for a provider type.
	/// </summary>
	public static string GetDescription(ProviderType providerType) => providerType switch
	{
		ProviderType.OpenCode => "OpenCode with CLI-first execution, reasoning variants, and optional REST API support",
		ProviderType.Claude => "Anthropic Claude Code with CLI and SDK support for MCP-aware automation",
		ProviderType.Copilot => "GitHub Copilot with CLI and SDK support, BYOK providers, and .mcp.json workspace MCP discovery",
		_ => "Unknown provider"
	};

	/// <summary>
	/// Gets the default executable name for a provider type.
	/// </summary>
	public static string GetDefaultExecutable(ProviderType providerType) => providerType switch
	{
		ProviderType.OpenCode => "opencode",
		ProviderType.Claude => "claude",
		ProviderType.Copilot => "copilot",
		_ => ""
	};

	/// <summary>
	/// Gets a brief description of the connection mode for a provider type.
	/// </summary>
	public static string GetModeDescription(ProviderType providerType, ProviderConnectionMode mode) => (providerType, mode) switch
	{
		(ProviderType.Copilot, ProviderConnectionMode.SDK) => "Uses the Microsoft.Copilot.SDK package for structured Copilot CLI sessions. Supports logged-in user sessions, GitHub tokens, or BYOK custom provider endpoints.",
		(ProviderType.Copilot, ProviderConnectionMode.CLI) => "Spawns the Copilot CLI for each job with prompt-mode automation, reasoning effort, BASH_ENV support, per-run MCP config injection, and additional directory allowances.",
		(ProviderType.Claude, ProviderConnectionMode.SDK) => "Uses the Anthropic .NET SDK for direct API access with an Anthropic API key.",
		(ProviderType.Claude, ProviderConnectionMode.CLI) => "Spawns the Claude Code CLI for each job with version-gated bare mode, worktree support, MCP config injection, and effort control.",
		(ProviderType.OpenCode, ProviderConnectionMode.REST) => "Connects to the OpenCode REST API server.",
		(ProviderType.OpenCode, ProviderConnectionMode.CLI) => "Spawns the OpenCode CLI for each job with reasoning variants, session forking, and MCP config injection.",
		_ => $"{mode} mode for {providerType}."
	};

	public static bool IsCopilotCustomProvider(Provider provider)
		=> provider.Type == ProviderType.Copilot
			&& provider.ConnectionMode == ProviderConnectionMode.SDK
			&& !string.IsNullOrWhiteSpace(provider.ApiEndpoint);

	public static string? GetConnectionTypeLabel(Provider provider) => (provider.Type, provider.ConnectionMode) switch
	{
		(ProviderType.Claude, ProviderConnectionMode.SDK) => "API Key",
		(ProviderType.Claude, ProviderConnectionMode.CLI) when !string.IsNullOrWhiteSpace(provider.ApiKey) => "API Key",
		(ProviderType.Claude, ProviderConnectionMode.CLI) => "Browser Login",
		(ProviderType.Copilot, ProviderConnectionMode.SDK) when IsCopilotCustomProvider(provider) => "Custom Provider",
		(ProviderType.Copilot, ProviderConnectionMode.SDK) when !string.IsNullOrWhiteSpace(provider.ApiKey) => "GitHub Token",
		(ProviderType.Copilot, ProviderConnectionMode.SDK) => "Logged-in User",
		(ProviderType.Copilot, ProviderConnectionMode.CLI) when !string.IsNullOrWhiteSpace(provider.ApiKey) => "GitHub Token",
		(ProviderType.Copilot, ProviderConnectionMode.CLI) => "Logged-in User",
		(ProviderType.OpenCode, ProviderConnectionMode.REST) => "API Key",
		(ProviderType.OpenCode, ProviderConnectionMode.CLI) when !string.IsNullOrWhiteSpace(provider.ApiKey) => "API Key",
		_ => null
	};

	public static IReadOnlyList<string> GetSupportedReasoningEfforts(ProviderType providerType, ProviderConnectionMode mode) => (providerType, mode) switch
	{
		// Claude Code takes low/medium/high/xhigh/max. "standard" is not an alias: the CLI
		// warns and falls back to its default effort, so it is only kept as a legacy input
		// that NormalizeReasoningEffort rewrites to "medium".
		(ProviderType.Claude, ProviderConnectionMode.CLI) => ["low", "medium", "high", "xhigh", "max"],
		(ProviderType.Claude, ProviderConnectionMode.SDK) => ["low", "medium", "high", "xhigh", "max"],
		// Copilot widened its effort levels to add none/minimal/max. CopilotProvider gates the
		// extra values by CLI version, so older CLIs still only receive low/medium/high/xhigh.
		(ProviderType.Copilot, ProviderConnectionMode.CLI) => ["none", "minimal", "low", "medium", "high", "xhigh", "max"],
		(ProviderType.Copilot, ProviderConnectionMode.SDK) => ["none", "minimal", "low", "medium", "high", "xhigh", "max"],
		(ProviderType.OpenCode, _) => ["minimal", "low", "medium", "high", "xhigh", "max"],
		_ => []
	};

	public static IReadOnlyList<string> GetSupportedReasoningEfforts(Provider provider)
		=> GetSupportedReasoningEfforts(provider.Type, provider.ConnectionMode);

	public static string? NormalizeReasoningEffort(string? reasoningEffort)
	{
		if (string.IsNullOrWhiteSpace(reasoningEffort)) return null;
		return reasoningEffort.Trim().ToLowerInvariant();
	}

	/// <summary>
	/// Normalizes an effort value for a specific provider, applying legacy aliases
	/// (e.g. Claude's "standard", saved by older builds, is sent as "medium").
	/// </summary>
	public static string? NormalizeReasoningEffort(Provider provider, string? reasoningEffort)
	{
		var normalized = NormalizeReasoningEffort(reasoningEffort);
		if (normalized == null) return null;

		if (provider.Type == ProviderType.Claude && normalized == "standard")
		{
			return "medium";
		}

		return normalized;
	}

	public static bool SupportsReasoningEffort(Provider provider, string? reasoningEffort)
	{
		var normalized = NormalizeReasoningEffort(provider, reasoningEffort);
		if (normalized == null)
		{
			return true;
		}

		return GetSupportedReasoningEfforts(provider).Contains(normalized, StringComparer.Ordinal);
	}

	/// <summary>
	/// Returns whether the "Update CLI" action is applicable for a given mode.
	/// </summary>
	public static bool SupportsCliUpdate(ProviderConnectionMode mode) => mode == ProviderConnectionMode.CLI;

	/// <summary>
	/// Whether the provider's CLI on the host can be signed in from the web UI. Claude Code prints a
	/// sign-in link and takes the code the page shows; Copilot uses GitHub's device code flow.
	/// </summary>
	public static bool SupportsHostSignIn(ProviderType providerType)
		=> providerType is ProviderType.Claude or ProviderType.Copilot;

	/// <summary>
	/// Whether the provider can be asked for its current usage on demand. Only CLI connections
	/// can be probed; SDK connections go through the API, which does not report subscription windows.
	/// </summary>
	public static bool SupportsUsageRefresh(Provider provider)
		=> provider.ConnectionMode == ProviderConnectionMode.CLI
			&& provider.Type is ProviderType.Claude or ProviderType.Copilot;

	/// <summary>
	/// Whether reading the provider's usage on demand costs nothing. Copilot reads the account's
	/// quota from its runtime without a model request; Claude Code has to spend one tiny request.
	/// </summary>
	public static bool IsUsageRefreshFree(Provider provider)
		=> provider.ConnectionMode == ProviderConnectionMode.CLI
			&& provider.Type == ProviderType.Copilot;

	/// <summary>Advisor setting that turns Claude Code's advisor off for a provider's runs.</summary>
	public const string AdvisorOff = "off";

	/// <summary>
	/// Advisor models offered for a Claude Code provider. Each is an alias that follows the newest
	/// model of its line. The advisor must be at least as capable as the job's model, so Sonnet and
	/// Haiku are left out: they could advise only a weaker job model.
	/// </summary>
	public static readonly IReadOnlyList<string> AdvisorModels = ["opus", "fable"];

	/// <summary>
	/// Whether the provider can pick an advisor model: a model the agent consults at hard moments
	/// through Claude Code's server-side advisor tool.
	/// </summary>
	public static bool SupportsAdvisor(Provider provider)
		=> provider.Type == ProviderType.Claude && provider.ConnectionMode == ProviderConnectionMode.CLI;

	/// <summary>
	/// When runs stop asking for an advisor. Claude Code retires it on January 5, 2027: 2.1.358
	/// drops the advisor tool during that day (UTC) whatever <c>--advisor</c> says.
	/// </summary>
	public static readonly DateTime AdvisorRetiredFromUtc = new(2027, 1, 6, 0, 0, 0, DateTimeKind.Utc);

	/// <summary>Whether Claude Code has stopped consulting advisor models.</summary>
	public static bool IsAdvisorRetired(DateTime utcNow) => utcNow >= AdvisorRetiredFromUtc;

	/// <summary>
	/// Trims an advisor setting. Blank (and any value on a provider without an advisor) means
	/// "leave it to Claude Code's own setting", <see cref="AdvisorOff"/> turns it off, and anything
	/// else is the advisor's model alias or ID.
	/// </summary>
	public static string? NormalizeAdvisorModel(Provider provider, string? advisorModel)
	{
		if (!SupportsAdvisor(provider) || string.IsNullOrWhiteSpace(advisorModel))
		{
			return null;
		}

		var trimmed = advisorModel.Trim();
		return string.Equals(trimmed, AdvisorOff, StringComparison.OrdinalIgnoreCase) ? AdvisorOff : trimmed;
	}

	/// <summary>
	/// Validates provider configuration and returns validation errors.
	/// </summary>
	public static IReadOnlyList<string> ValidateConfiguration(Provider provider)
	{
		var errors = new List<string>();

		// Validate connection mode is supported
		if (!SupportsMode(provider.Type, provider.ConnectionMode))
		{
			errors.Add($"{provider.Type} does not support {provider.ConnectionMode} connection mode.");
		}

		// Validate endpoint requirements
		if (provider.ConnectionMode == ProviderConnectionMode.REST)
		{
			if (string.IsNullOrWhiteSpace(provider.ApiEndpoint))
			{
				errors.Add("API Endpoint is required for REST connection mode.");
			}
			else if (!IsValidHttpEndpoint(provider.ApiEndpoint))
			{
				errors.Add("API Endpoint must be a valid HTTP or HTTPS URL.");
			}
		}
		else if (!string.IsNullOrWhiteSpace(provider.ApiEndpoint) && !IsValidHttpEndpoint(provider.ApiEndpoint))
		{
			errors.Add("API Endpoint must be a valid HTTP or HTTPS URL.");
		}

		// Validate SDK mode requirements
		if (provider.ConnectionMode == ProviderConnectionMode.SDK)
		{
			if (provider.Type == ProviderType.Claude && string.IsNullOrWhiteSpace(provider.ApiKey))
			{
				errors.Add("API Key is required for Claude SDK connection mode.");
			}

			if (IsCopilotCustomProvider(provider) && string.IsNullOrWhiteSpace(provider.ApiKey))
			{
				errors.Add("API Key is required for Copilot SDK custom provider connections.");
			}
		}

		if (!SupportsReasoningEffort(provider, provider.DefaultReasoningEffort))
		{
			errors.Add($"{provider.Type} {provider.ConnectionMode} does not support the selected reasoning effort.");
		}

		return errors;
	}

	private static bool IsValidHttpEndpoint(string endpoint)
		=> Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
			&& (uri.Scheme == "http" || uri.Scheme == "https");
}
