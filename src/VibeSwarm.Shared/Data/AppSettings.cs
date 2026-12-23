using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using VibeSwarm.Shared.Validation;

namespace VibeSwarm.Shared.Data;

/// <summary>
/// Represents application-wide settings stored in the database.
/// This is a single-row table that stores global configuration.
/// </summary>
public class AppSettings
{
	public const int DefaultCriticalErrorLogRetentionDays = 30;
	public const int DefaultCriticalErrorLogMaxEntries = 200;
	public const int MinCriticalErrorLogRetentionDays = 1;
	public const int MaxCriticalErrorLogRetentionDays = 365;
	public const int MinCriticalErrorLogMaxEntries = 10;
	public const int MaxCriticalErrorLogMaxEntries = 5000;

	public Guid Id { get; set; }

	/// <summary>
	/// The default directory where new projects will be created.
	/// This path is automatically prefixed when creating a new Project.
	/// </summary>
	[StringLength(1000)]
	public string? DefaultProjectsDirectory { get; set; }

	[Required]
	[StringLength(100)]
	public string TimeZoneId { get; set; } = "UTC";

	/// <summary>
	/// When the settings were last updated.
	/// </summary>
	public DateTime? UpdatedAt { get; set; }

	/// <summary>
	/// Whether to wrap job prompts with XML-tagged structure including project context.
	/// </summary>
	public bool EnablePromptStructuring { get; set; } = true;

	/// <summary>
	/// Whether to inject the project repo map into the system prompt.
	/// </summary>
	public bool InjectRepoMap { get; set; } = true;

	/// <summary>
	/// Whether to inject efficiency rules into the system prompt to reduce wasted tokens.
	/// </summary>
	public bool InjectEfficiencyRules { get; set; } = true;

	/// <summary>
	/// Whether provider-attributed git commits should be used when jobs or providers create commits.
	/// </summary>
	public bool EnableCommitAttribution { get; set; } = true;

	/// <summary>
	/// Whether to serve the app over HTTPS with its self-signed certificate as well as HTTP.
	/// Off by default, so browsers on the LAN or a VPN open it without a certificate warning.
	/// Read once at startup, so a change applies after the app restarts.
	/// </summary>
	public bool EnableHttps { get; set; }

	/// <summary>
	/// Whether every job gets Playwright MCP with the host's Chromium, whichever provider runs it, so
	/// agents can open and screenshot the web app they build. Projects with a web environment get it
	/// either way. Jobs only get it while Node.js and a Chromium are installed.
	/// </summary>
	public bool EnableBrowserTools { get; set; } = true;

	/// <summary>
	/// Whether the images a run's tools return, such as screenshots, are saved with its messages so
	/// they still show once the job finishes. They are deleted with the job. When off, they show only
	/// while the job runs.
	/// </summary>
	public bool KeepJobScreenshots { get; set; } = true;

	/// <summary>
	/// Whether an inference model answers an agent's question, so the job carries on instead of
	/// waiting for the user: one the agent stops to ask mid-run, or one it ends its run with ("Should
	/// I also…?"), which continues the same session. Needs an enabled inference provider; questions
	/// asking for credentials, or that the model judges only the user can answer, still wait.
	/// </summary>
	public bool InferenceAnswersAgentQuestions { get; set; } = true;

	[Range(MinCriticalErrorLogRetentionDays, MaxCriticalErrorLogRetentionDays)]
	public int CriticalErrorLogRetentionDays { get; set; } = DefaultCriticalErrorLogRetentionDays;

	[Range(MinCriticalErrorLogMaxEntries, MaxCriticalErrorLogMaxEntries)]
	public int CriticalErrorLogMaxEntries { get; set; } = DefaultCriticalErrorLogMaxEntries;

	/// <summary>
	/// The team's Lead: the profile that plans each job on a project working as a team, and
	/// suggests what to build next. Null leaves the team without one. Projects copy it into
	/// their own Lead settings (TeamLinks), so every consumer keeps reading the project.
	/// </summary>
	public Guid? TeamLeadProfileId { get; set; }

	/// <summary>The team's reviewer: the profile that checks each job's work (see <see cref="TeamLeadProfileId"/>).</summary>
	public Guid? TeamReviewProfileId { get; set; }

	[StringLength(ValidationLimits.IdeaPromptTemplateMaxLength)]
	public string? IdeaImplementationPromptTemplate { get; set; }

	[StringLength(ValidationLimits.IdeaPromptTemplateMaxLength)]
	public string? ApprovedIdeaImplementationPromptTemplate { get; set; }

	/// <summary>
	/// When set, the worker starts no further jobs. Running jobs are unaffected unless the
	/// caller also cancels them. This is the stop switch for unattended operation: one
	/// flag, checked on every dispatch, that survives a restart.
	/// </summary>
	public bool JobQueuePaused { get; set; }

	/// <summary>Why the queue was paused, shown wherever the paused state is surfaced.</summary>
	[StringLength(ValidationLimits.JobQueuePausedReasonMaxLength)]
	public string? JobQueuePausedReason { get; set; }

	/// <summary>When the queue was paused.</summary>
	public DateTime? JobQueuePausedAt { get; set; }

	/// <summary>
	/// How many jobs run at once across all projects. Each project still runs one job at a time,
	/// and each provider at most its own <see cref="Providers.Provider.MaxConcurrentJobs"/>.
	/// Only admins change it (<c>PUT api/settings/max-concurrent-jobs</c>);
	/// <see cref="Services.ISettingsService.UpdateSettingsAsync"/> leaves it alone.
	/// </summary>
	[Range(JobConcurrency.MinJobs, JobConcurrency.MaxJobs)]
	public int MaxConcurrentJobs { get; set; } = JobConcurrency.DefaultTotalJobs;

	/// <summary>
	/// Optional GitHub personal access token used when querying the skills marketplace.
	/// Anonymous requests are limited to 60/hour; an unscoped read-only token raises that
	/// to 5000/hour. The token is only used for outbound requests to <c>api.github.com</c>
	/// and is never sent to a CLI agent.
	/// </summary>
	[StringLength(200)]
	public string? GitHubToken { get; set; }

	/// <summary>
	/// The VAPID key pair push notifications are signed with, base64url, made the first time a
	/// device turns notifications on. Replacing it silently breaks every device's subscription.
	/// </summary>
	[StringLength(200)]
	public string? WebPushPublicKey { get; set; }

	/// <summary>Never leaves the server: the settings API would otherwise hand it to the browser.</summary>
	[JsonIgnore]
	[StringLength(200)]
	public string? WebPushPrivateKey { get; set; }
}
