using VibeSwarm.Shared.Providers;

namespace VibeSwarm.Shared.Data;

/// <summary>
/// Something a provider CLI said about itself that will change how it runs jobs: a feature it is
/// retiring, or an option VibeSwarm passes that it no longer accepts. Recorded once per CLI and
/// message, then counted each time it is seen again, so a harness change shows up on the
/// Providers page before it breaks jobs.
/// </summary>
public class ProviderNotice
{
	public const int MessageMaxLength = 1000;
	public const int SourceMaxLength = 100;
	public const int FingerprintMaxLength = 64;
	public const int CliVersionMaxLength = 50;

	public Guid Id { get; set; } = Guid.NewGuid();

	/// <summary>The CLI that said it. Notices belong to the CLI, not to one connection.</summary>
	public ProviderType ProviderType { get; set; }

	public ProviderNoticeKind Kind { get; set; }

	/// <summary>The notice in the CLI's own words.</summary>
	public string Message { get; set; } = string.Empty;

	/// <summary>Where it was seen: stderr, a stream event such as <c>system/notification</c>, or the CLI's settings.</summary>
	public string? Source { get; set; }

	/// <summary>Identifies the notice across runs; digits are ignored, so dates and counts don't make a new one.</summary>
	public string Fingerprint { get; set; } = string.Empty;

	/// <summary>The CLI version it was last seen on, when known.</summary>
	public string? CliVersion { get; set; }

	public DateTime FirstSeenAt { get; set; } = DateTime.UtcNow;

	public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;

	public int SeenCount { get; set; } = 1;

	/// <summary>The last job whose output carried it.</summary>
	public Guid? LastJobId { get; set; }

	/// <summary>Set when someone has read it and hidden it.</summary>
	public DateTime? DismissedAt { get; set; }
}

public enum ProviderNoticeKind
{
	/// <summary>A feature the CLI says is deprecated, closing or going away.</summary>
	Deprecation = 0,

	/// <summary>The CLI refused an option or value it was launched with.</summary>
	RejectedOption = 1
}
