using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using VibeSwarm.Shared.Validation;

namespace VibeSwarm.Shared.Data;

/// <summary>
/// A saved login for an outside service (a hosting panel, a DNS provider, an admin site) that jobs
/// may use on the user's behalf. Not tied to one project: each project picks the credentials its
/// jobs always get, and a single job can be given others. The secrets are encrypted at rest and
/// write-only from the editor; a run gets them as shell variables and as Playwright secrets, and
/// a 2FA key never leaves VibeSwarm (the run asks for the current code).
/// </summary>
public class Credential
{
	public const int NameMaxLength = 100;
	public const int NotesMaxLength = 1000;

	public Guid Id { get; set; }

	[Required]
	[StringLength(NameMaxLength, MinimumLength = 1)]
	public string Name { get; set; } = string.Empty;

	/// <summary>Where to sign in, or the service's API address. Optional.</summary>
	[StringLength(1000)]
	[AbsoluteUrl]
	public string? Url { get; set; }

	/// <summary>
	/// What the account is for and what jobs may do with it. Shown to the agent beside the login.
	/// </summary>
	[StringLength(NotesMaxLength)]
	public string? Notes { get; set; }

	/// <summary>Off: no job gets it, whatever projects and jobs ask for.</summary>
	public bool IsEnabled { get; set; } = true;

	/// <summary>The login name. Shown in the editor and to the agent; stored encrypted.</summary>
	[NotMapped]
	[StringLength(200)]
	public string? Username { get; set; }

	/// <summary>Write-only: a new password to save. Blank keeps the saved one.</summary>
	[NotMapped]
	[StringLength(500)]
	public string? Password { get; set; }

	[NotMapped]
	public bool ClearPassword { get; set; }

	/// <summary>Set by the server when a password is saved.</summary>
	[NotMapped]
	public bool HasPassword { get; set; }

	/// <summary>
	/// Write-only: the authenticator (TOTP) key, Base32 or an otpauth:// link. Jobs get the
	/// current code from VibeSwarm, never the key.
	/// </summary>
	[NotMapped]
	[StringLength(1000)]
	public string? TotpSecret { get; set; }

	[NotMapped]
	public bool ClearTotpSecret { get; set; }

	/// <summary>Set by the server when a 2FA key is saved.</summary>
	[NotMapped]
	public bool HasTotpSecret { get; set; }

	/// <summary>Write-only: an API key or token for the service. Blank keeps the saved one.</summary>
	[NotMapped]
	[StringLength(4000)]
	public string? ApiToken { get; set; }

	[NotMapped]
	public bool ClearApiToken { get; set; }

	/// <summary>Set by the server when an API token is saved.</summary>
	[NotMapped]
	public bool HasApiToken { get; set; }

	[JsonIgnore]
	public string? UsernameCiphertext { get; set; }

	[JsonIgnore]
	public string? PasswordCiphertext { get; set; }

	[JsonIgnore]
	public string? TotpSecretCiphertext { get; set; }

	[JsonIgnore]
	public string? ApiTokenCiphertext { get; set; }

	/// <summary>
	/// The command a run prints this login's current 2FA code with, set while a job starts.
	/// </summary>
	[NotMapped]
	[JsonIgnore]
	public string? TotpCommand { get; set; }

	/// <summary>
	/// The secret names a run's Playwright MCP fills in with this credential's values, set while a
	/// job starts. Empty when the run's browser has none of them.
	/// </summary>
	[NotMapped]
	[JsonIgnore]
	public IReadOnlyList<string> BrowserSecretNames { get; set; } = [];

	/// <summary>The projects whose jobs always get this credential. Filled and saved by the server.</summary>
	[NotMapped]
	public List<Guid> ProjectIds { get; set; } = [];

	[JsonIgnore]
	public ICollection<CredentialProject> ProjectLinks { get; set; } = new List<CredentialProject>();

	public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

	public DateTime? UpdatedAt { get; set; }

	/// <summary>When a job was last given this credential.</summary>
	public DateTime? LastUsedAt { get; set; }

	/// <summary>The job that was last given this credential.</summary>
	public Guid? LastUsedJobId { get; set; }
}

/// <summary>A project whose jobs always get a credential.</summary>
public class CredentialProject
{
	public Guid CredentialId { get; set; }

	public Guid ProjectId { get; set; }
}
