using VibeSwarm.Shared.Data;

namespace VibeSwarm.Shared.Models;

public enum SafetySeverity
{
	/// <summary>Worth knowing; nothing to do.</summary>
	Notice = 0,

	/// <summary>Unusual enough to look at. Jobs still run.</summary>
	Warning = 1,

	/// <summary>Looks like malware. The project's jobs wait until the user has looked.</summary>
	Danger = 2
}

/// <summary>Something the malware scan found in a project's files.</summary>
public sealed class SafetyFinding
{
	public SafetySeverity Severity { get; set; }

	/// <summary>The check that found it, such as <c>hidden-code</c>.</summary>
	public string Rule { get; set; } = string.Empty;

	public string Title { get; set; } = string.Empty;
	public string File { get; set; } = string.Empty;
	public int Line { get; set; }

	/// <summary>The suspicious text, shortened. It comes from the repository: show it as plain text only.</summary>
	public string? Excerpt { get; set; }

	/// <summary>Identifies this exact finding, so allowing it doesn't allow a changed one.</summary>
	public string Fingerprint { get; set; } = string.Empty;
}

/// <summary>A model's opinion on the findings. It never lifts a hold: the files it read can lie to it.</summary>
public sealed class SafetyReview
{
	public string Text { get; set; } = string.Empty;
	public string? ReviewedBy { get; set; }
	public DateTime ReviewedAtUtc { get; set; }
}

/// <summary>What the last scan of a project found, and which of it the user allowed.</summary>
public sealed class ProjectSafetyReport
{
	public DateTime ScannedAtUtc { get; set; }

	/// <summary>The commit that was scanned; a job on the same one needs no new scan.</summary>
	public string? Commit { get; set; }

	public int RulesVersion { get; set; }
	public int FilesScanned { get; set; }
	public List<SafetyFinding> Findings { get; set; } = [];
	public List<string> AllowedFingerprints { get; set; } = [];
	public SafetyReview? Review { get; set; }

	public IEnumerable<SafetyFinding> BlockingFindings() =>
		Findings.Where(finding => finding.Severity == SafetySeverity.Danger && !AllowedFingerprints.Contains(finding.Fingerprint));
}

/// <summary>How a project is protected right now.</summary>
public sealed class ProjectSafetyStatus
{
	public ProjectTrust Trust { get; set; }

	/// <summary>Why protected projects can't run on this host, or null when they can.</summary>
	public string? SandboxProblem { get; set; }

	/// <summary>The last scan; null when the project hasn't been scanned.</summary>
	public ProjectSafetyReport? Report { get; set; }

	/// <summary>Whether a model is set up that could be asked about the findings.</summary>
	public bool CanReview { get; set; }

	/// <summary>Set when a requested review gave no answer.</summary>
	public string? ReviewError { get; set; }
}

/// <summary>The user's answer to whether a project's code is their own.</summary>
public sealed record ProjectTrustChoice(Guid ProjectId, bool Trusted);
