using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using System.ComponentModel.DataAnnotations;
using VibeSwarm.Shared.Validation;

namespace VibeSwarm.Shared.Data;

/// <summary>
/// Specifies the auto-commit behavior after a job completes successfully.
/// </summary>
public enum AutoCommitMode
{
    /// <summary>
    /// No automatic commit. Changes must be committed manually.
    /// </summary>
    Off = 0,

    /// <summary>
    /// Automatically commit changes after job completion, but do not push.
    /// </summary>
    CommitOnly = 1,

    /// <summary>
    /// Automatically commit and push changes after job completion.
    /// </summary>
    CommitAndPush = 2
}

/// <summary>
/// What sets off a project's automatic deploys.
/// </summary>
public enum AutoDeployTrigger
{
	/// <summary>
	/// Deploys once a job has finished and the project has nothing left queued or running, so a
	/// batch of jobs ships as one release.
	/// </summary>
	AfterJobs = 0,

	/// <summary>
	/// Deploys whatever is waiting at set times.
	/// </summary>
	Schedule = 1
}

/// <summary>
/// Whether the user vouches for a project's code. Only <see cref="Trusted"/> lifts the protection.
/// </summary>
public enum ProjectTrust
{
	/// <summary>Not asked yet: the project was added before VibeSwarm did. Protected.</summary>
	Undecided = 0,

	/// <summary>The user left the protection on.</summary>
	Protected = 1,

	/// <summary>The user's own code, or code they trust as much: jobs run without a sandbox or scan.</summary>
	Trusted = 2
}

public class Project
{
	public Guid Id { get; set; }

	/// <summary>
	/// Whether the project's code may run on this machine as the user. Anything but
	/// <see cref="ProjectTrust.Trusted"/> runs in a sandbox and is scanned for malware first.
	/// </summary>
	public ProjectTrust Trust { get; set; }

	[NotMapped, JsonIgnore]
	public bool IsTrusted => Trust == ProjectTrust.Trusted;

	/// <summary>
	/// The result of the last scan of a protected project, as JSON (<see cref="VibeSwarm.Shared.Models.ProjectSafetyReport"/>).
	/// Kept by the server, like the one below; a project form never changes them.
	/// </summary>
	[JsonIgnore]
	public string? SafetyReportJson { get; set; }

	/// <summary>Whether the last scan found something that holds the project's jobs until the user has looked.</summary>
	public bool SafetyBlocked { get; set; }

    [Required]
    [StringLength(ValidationLimits.ProjectNameMaxLength, MinimumLength = 1)]
    public string Name { get; set; } = string.Empty;

    [StringLength(ValidationLimits.ProjectDescriptionMaxLength)]
    public string? Description { get; set; }

    [Required]
    [StringLength(ValidationLimits.ProjectWorkingPathMaxLength, MinimumLength = 1)]
    public string WorkingPath { get; set; } = string.Empty;

    /// <summary>
    /// Optional GitHub repository in "owner/repo" format.
    /// Used when creating a project from a GitHub repository.
    /// </summary>
    [StringLength(ValidationLimits.ProjectGitHubRepositoryMaxLength)]
    public string? GitHubRepository { get; set; }

	public AutoCommitMode AutoCommitMode { get; set; } = AutoCommitMode.Off;

	/// <summary>
	/// Controls whether job results stay on a branch or should be delivered through a pull request.
	/// </summary>
	public GitChangeDeliveryMode GitChangeDeliveryMode { get; set; } = GitChangeDeliveryMode.CommitToBranch;

	/// <summary>
	/// Optional default target branch used when jobs create pull requests or merge changes.
	/// </summary>
	[StringLength(ValidationLimits.ProjectDefaultTargetBranchMaxLength)]
	public string? DefaultTargetBranch { get; set; }

	/// <summary>
	/// Branch jobs work on and push to. When empty, jobs use whatever branch the checkout is on.
	/// </summary>
	[StringLength(ValidationLimits.ProjectBranchMaxLength)]
	public string? DevelopmentBranch { get; set; }

	/// <summary>
	/// Branch CI/CD releases from. Deploying merges the development branch into it.
	/// </summary>
	[StringLength(ValidationLimits.ProjectBranchMaxLength)]
	public string? ReleaseBranch { get; set; }

	/// <summary>
	/// Whether VibeSwarm deploys this project by itself. Needs both branches above.
	/// </summary>
	public bool AutoDeployEnabled { get; set; }

	public AutoDeployTrigger AutoDeployTrigger { get; set; } = AutoDeployTrigger.AfterJobs;

	/// <summary>How often a <see cref="AutoDeployTrigger.Schedule"/> deploys: hourly, daily or weekly.</summary>
	public JobScheduleFrequency AutoDeployFrequency { get; set; } = JobScheduleFrequency.Daily;

	/// <summary>The hour a scheduled deploy runs, in the time zone set in Settings.</summary>
	[Range(0, 23)]
	public int AutoDeployHour { get; set; } = 2;

	[Range(0, 59)]
	public int AutoDeployMinute { get; set; }

	public DayOfWeek AutoDeployWeeklyDay { get; set; } = DayOfWeek.Monday;

	/// <summary>
	/// When auto-deploy last acted on this project; jobs finishing after it set off the next
	/// deploy. Kept by the server, like the three below: a project form never changes them.
	/// </summary>
	public DateTime? AutoDeployCheckedAtUtc { get; set; }

	/// <summary>When the next scheduled deploy runs, or a failed automatic one is tried again.</summary>
	public DateTime? AutoDeployNextRunAtUtc { get; set; }

	/// <summary>Why the last deploy, automatic or not, didn't go out. Cleared by one that does.</summary>
	[StringLength(ValidationLimits.ProjectDeployErrorMaxLength)]
	public string? DeployError { get; set; }

	/// <summary>
	/// The job last queued to resolve conflicts between the branches, until a deploy goes through.
	/// Auto-deploy queues no second one, so conflicts a provider can't resolve don't keep spending usage.
	/// </summary>
	public Guid? DeployConflictJobId { get; set; }

	/// <summary>
	/// Whether jobs on this project are worked by a team: the Lead plans each job before it
	/// builds, the project's Build profile builds it, and the reviewer checks it. The Lead and
	/// the reviewer come from the team set once in Settings (<see cref="AppSettings"/>) unless
	/// <see cref="TeamOverrides"/> says this project picked its own.
	/// </summary>
	public bool TeamEnabled { get; set; }

	/// <summary>The team roles this project fills with its own profile instead of the team's.</summary>
	public TeamRoles TeamOverrides { get; set; }

	/// <summary>
	/// Whether a second model reviews each job's work before it is delivered. Problems it finds
	/// go back to the job's agent, in the same session, for up to <see cref="JobReview.MaxRounds"/> fixes.
	/// Review never holds back delivery: when the reviewer can't run, the work is delivered as it is.
	/// </summary>
	public bool ReviewEnabled { get; set; }

	/// <summary>The coding provider (Claude or Copilot, run read-only) that reviews jobs.</summary>
	public Guid? ReviewProviderId { get; set; }

	/// <summary>The inference provider that reviews jobs from the diff alone, when no coding provider is set.</summary>
	public Guid? ReviewInferenceProviderId { get; set; }

	[StringLength(ValidationLimits.ProjectPlanningModelIdMaxLength)]
	public string? ReviewModelId { get; set; }

	[StringLength(ValidationLimits.ReasoningEffortMaxLength)]
	public string? ReviewReasoningEffort { get; set; }

	/// <summary>The profile the reviewer comes from (see <see cref="PlanningProfileId"/>).</summary>
	public Guid? ReviewProfileId { get; set; }

	/// <summary>
	/// The profile that reviews each new job that names no reviewer of its own, whether or not the
	/// team works the project; a team job the team's reviewer checks keeps that one. Copied onto the
	/// job as it is created (<see cref="Job.ReviewProfileId"/>), so jobs from ideas, schedules and
	/// Auto-Pilot are reviewed too. Null leaves such jobs unreviewed.
	/// </summary>
	public Guid? DefaultReviewProfileId { get; set; }

	/// <summary>The coding provider (Claude or Copilot, run read-only) that acts as the project's Lead.</summary>
	public Guid? LeadProviderId { get; set; }

	[StringLength(ValidationLimits.ProjectPlanningModelIdMaxLength)]
	public string? LeadModelId { get; set; }

	[StringLength(ValidationLimits.ReasoningEffortMaxLength)]
	public string? LeadReasoningEffort { get; set; }

	/// <summary>The profile the Lead comes from (see <see cref="PlanningProfileId"/>).</summary>
	public Guid? LeadProfileId { get; set; }

	/// <summary>
	/// The profile a running job can ask for a second opinion on a decision. Claude and Copilot
	/// profiles read the repository; inference profiles see only the question.
	/// </summary>
	public Guid? DecisionsProfileId { get; set; }

	/// <summary>The profile a running job can ask to research a question (see <see cref="DecisionsProfileId"/>).</summary>
	public Guid? ResearchProfileId { get; set; }

	/// <summary>
	/// Where the owner wants the project to go: priorities, what matters most, what is off limits.
	/// The Lead steers its suggestions by it.
	/// </summary>
	[StringLength(LeadReviewLimits.DirectionMaxLength)]
	public string? LeadDirection { get; set; }

	/// <summary>
	/// Default inference provider for idea generation (e.g., Grok, Ollama).
	/// Used as the default in Auto-Pilot and suggestion workflows.
	/// </summary>
	public Guid? IdeaInferenceProviderId { get; set; }

	/// <summary>
	/// The inference profile that suggests ideas for this project; the idea provider and model
	/// beside it are copied from it. Null, with no provider either, leaves ideas to the coding provider.
	/// </summary>
	public Guid? IdeasProfileId { get; set; }

	/// <summary>
	/// Default inference model for idea generation. When null, uses the provider's default.
	/// </summary>
	[StringLength(200)]
	public string? IdeaInferenceModelId { get; set; }

	/// <summary>
	/// Optional inference provider used to generate auto-commit summaries.
	/// When null, commit summaries continue to come from the coding provider output.
	/// </summary>
	public Guid? CommitSummaryInferenceProviderId { get; set; }

	/// <summary>
	/// The inference profile that writes commit messages; the provider and model beside it are
	/// copied from it. Null, with no provider either, leaves them to the coding provider.
	/// </summary>
	public Guid? CommitSummaryProfileId { get; set; }

	/// <summary>
	/// Optional inference model used to generate auto-commit summaries.
	/// When null, the selected inference provider's default commit-summary/default model is used.
	/// </summary>
	[StringLength(200)]
	public string? CommitSummaryInferenceModelId { get; set; }

	/// <summary>
	/// Optional folder the project is grouped under on the projects list.
	/// </summary>
	public Guid? FolderId { get; set; }

	public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? UpdatedAt { get; set; }
    public ICollection<Job> Jobs { get; set; } = new List<Job>();
    public ICollection<Idea> Ideas { get; set; } = new List<Idea>();
    public ICollection<ProjectProvider> ProviderSelections { get; set; } = new List<ProjectProvider>();
    public ICollection<ProjectEnvironment> Environments { get; set; } = new List<ProjectEnvironment>();

	/// <summary>
	/// The repositories this project works on besides <see cref="WorkingPath"/>, which is always the
	/// first. With any here, jobs start in the project's own VibeSwarm folder rather than in a repository.
	/// </summary>
	public ICollection<ProjectRepository> AdditionalRepositories { get; set; } = new List<ProjectRepository>();

	[NotMapped, JsonIgnore]
	public bool HasSeveralRepositories => AdditionalRepositories.Count > 0;

	/// <summary>
	/// Every repository of the project, its own folder first, which goes by the project's id.
	/// </summary>
	public List<ProjectRepository> GetRepositories() =>
	[
		new ProjectRepository
		{
			Id = Id,
			ProjectId = Id,
			Name = ProjectRepository.GetFolderName(WorkingPath),
			Path = WorkingPath,
			GitHubRepository = GitHubRepository,
			Branch = DevelopmentBranch,
			BuildCommand = BuildCommand,
			TestCommand = TestCommand
		},
		.. AdditionalRepositories.OrderBy(repository => repository.SortOrder)
	];

	/// <summary>
	/// The skills a job on this project can load: every skill that is switched on. Filled in when
	/// a job starts; not stored.
	/// </summary>
	[NotMapped, JsonIgnore]
	public IReadOnlyList<Skill> AvailableSkills { get; set; } = [];

    /// <summary>
    /// Other projects linked to this one. Jobs are told about them for context.
    /// </summary>
    public ICollection<ProjectLink> Links { get; set; } = new List<ProjectLink>();

    /// <summary>
    /// Optional per-project instructions injected into every job prompt.
    /// E.g., coding conventions, framework preferences, language requirements.
    /// </summary>
    [StringLength(ValidationLimits.ProjectPromptContextMaxLength)]
    public string? PromptContext { get; set; }

    /// <summary>
    /// Persistent per-project memory captured across agent runs.
    /// Agents should read this before starting work and update it when they discover durable
    /// project context or correct a mistake so future runs do not repeat it.
    /// </summary>
    [StringLength(ValidationLimits.ProjectMemoryMaxLength)]
    public string? Memory { get; set; }

    /// <summary>
    /// Cached repo map (compact file tree) generated from the project directory.
    /// Injected into the system prompt to give agents a head start on project structure.
    /// Only the server reads it, so it isn't sent with every project in a list.
    /// </summary>
    [JsonIgnore]
    public string? RepoMap { get; set; }

    /// <summary>
    /// When the repo map was last generated. Used to determine staleness (regenerate after 24h).
    /// </summary>
    public DateTime? RepoMapGeneratedAt { get; set; }

    /// <summary>
    /// Whether the project is active. Inactive projects are hidden from the dashboard
    /// and shown with reduced emphasis in other views.
    /// </summary>
    public bool IsActive { get; set; } = true;

    public bool IdeasProcessingActive { get; set; }

	/// <summary>
	/// Whether to auto-commit changes when jobs from ideas complete during auto-processing
	/// </summary>
	public bool IdeasAutoCommit { get; set; }

	/// <summary>
	/// Optional provider override used while Start All idea auto-processing is active.
	/// </summary>
	public Guid? IdeasProcessingProviderId { get; set; }

	/// <summary>
	/// The profile queued ideas run on while Start All is active; the provider and model beside it
	/// are copied from it. Null, with no provider either, runs them on the project's Build profile.
	/// </summary>
	public Guid? IdeasProcessingProfileId { get; set; }

	/// <summary>
	/// Optional model override used while Start All idea auto-processing is active.
	/// </summary>
	[StringLength(ValidationLimits.JobScheduleModelIdMaxLength)]
	public string? IdeasProcessingModelId { get; set; }

	/// <summary>
	/// Whether to verify the build succeeds before auto-committing or pushing job results.
	/// When enabled, the configured BuildCommand is executed after job completion.
	/// If the build fails, changes are not auto-committed or pushed.
	/// </summary>
	public bool BuildVerificationEnabled { get; set; }

	/// <summary>
	/// Shell command to verify the project builds successfully (e.g., "dotnet build", "npm run build", "cargo build").
	/// Executed in the project's working directory after a job completes and before auto-commit.
	/// </summary>
	[StringLength(500)]
	public string? BuildCommand { get; set; }

	/// <summary>
	/// Optional shell command to verify tests pass (e.g., "dotnet test", "npm test", "cargo test").
	/// Executed after the build command succeeds. If tests fail, changes are not auto-committed.
	/// </summary>
	[StringLength(500)]
	public string? TestCommand { get; set; }
}
