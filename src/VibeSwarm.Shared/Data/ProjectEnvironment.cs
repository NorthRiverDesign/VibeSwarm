using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using VibeSwarm.Shared.Validation;

namespace VibeSwarm.Shared.Data;

public enum EnvironmentType
{
	Web = 0,
	Release = 1,
	Other = 2,
	Database = 3,

	/// <summary>
	/// A host jobs reach over SSH (ssh://user@host:port) with this machine's key, to read logs,
	/// config and data where the app runs. No password: the user goes in the URL.
	/// </summary>
	Server = 4
}

public enum EnvironmentStage
{
	Production = 0,
	Development = 1,
	Local = 2
}

public class ProjectEnvironment
{
	public Guid Id { get; set; }

	public Guid ProjectId { get; set; }

	[JsonIgnore]
	public Project? Project { get; set; }

	[Required]
	[StringLength(100, MinimumLength = 1)]
	public string Name { get; set; } = string.Empty;

	[StringLength(1000)]
	public string? Description { get; set; }

	[Required]
	[StringLength(1000, MinimumLength = 1)]
	[AbsoluteUrl]
	public string Url { get; set; } = string.Empty;

	public EnvironmentType Type { get; set; } = EnvironmentType.Web;

	public EnvironmentStage Stage { get; set; } = EnvironmentStage.Production;

	public bool IsPrimary { get; set; }

	public bool IsEnabled { get; set; } = true;

	public int SortOrder { get; set; }

	[NotMapped]
	[StringLength(200)]
	public string? Username { get; set; }

	[NotMapped]
	[StringLength(500)]
	public string? Password { get; set; }

	[NotMapped]
	public bool ClearPassword { get; set; }

	[JsonIgnore]
	[StringLength(4000)]
	public string? UsernameCiphertext { get; set; }

	[JsonIgnore]
	[StringLength(4000)]
	public string? PasswordCiphertext { get; set; }

	[NotMapped]
	public bool HasPassword => !string.IsNullOrEmpty(PasswordCiphertext) || !string.IsNullOrEmpty(Password);

	/// <summary>
	/// The login's authenticator (TOTP) key, as typed: Base32 or an otpauth:// link. Write-only
	/// from the editor, and never handed to a job: jobs get the current code from VibeSwarm.
	/// </summary>
	[NotMapped]
	[StringLength(1000)]
	public string? TotpSecret { get; set; }

	[NotMapped]
	public bool ClearTotpSecret { get; set; }

	/// <summary>Set by the server when a key is saved, so the editor can offer to keep or remove it.</summary>
	[NotMapped]
	public bool HasTotpSecret { get; set; }

	[JsonIgnore]
	[StringLength(4000)]
	public string? TotpSecretCiphertext { get; set; }

	/// <summary>
	/// The command a run prints this login's current 2FA code with, set while a job starts. Null
	/// when there is no key or the run can't reach VibeSwarm for codes.
	/// </summary>
	[NotMapped]
	[JsonIgnore]
	public string? TotpCommand { get; set; }

	public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

	/// <summary>
	/// A web app, database or generic service can hold a login. A release page has none, and a
	/// server is reached with this machine's SSH key, its user named in the URL.
	/// </summary>
	public static bool SupportsLogin(EnvironmentType type) => type is not (EnvironmentType.Release or EnvironmentType.Server);

	public DateTime? UpdatedAt { get; set; }
}
