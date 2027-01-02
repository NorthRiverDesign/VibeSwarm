namespace VibeSwarm.Shared.Validation;

public static class ValidationLimits
{
	public const int ProjectNameMaxLength = 100;
	public const int ProjectDescriptionMaxLength = 2000;
	public const int ProjectWorkingPathMaxLength = 500;
	public const int ProjectGitHubRepositoryMaxLength = 200;
	public const int ProjectGitHubDescriptionMaxLength = 1000;
	public const int ProjectDefaultTargetBranchMaxLength = 250;
	public const int ProjectBranchMaxLength = 250;
	public const int ProjectRepositoryNameMaxLength = 60;
	public const int ProjectDeployErrorMaxLength = 2000;
	public const int ProjectPlanningModelIdMaxLength = 200;
	public const int ReasoningEffortMaxLength = 32;
	public const int ProviderAdvisorModelMaxLength = 200;
	public const int ProjectPromptContextMaxLength = 4000;
	public const int ProjectMemoryMaxLength = 50000;
	public const int ProjectFolderNameMaxLength = 100;
	public const int FolderManagerNotesMaxLength = 2000;
	public const int FolderManagerReportMaxLength = 100000;
	public const int JobSchedulePromptMaxLength = 2000;
	public const int JobScheduleModelIdMaxLength = 200;
	public const int JobScheduleLastErrorMaxLength = 1000;
	public const int JobScheduleIdeaCountMin = 1;
	public const int JobScheduleIdeaCountMax = 7;
	public const int JobTemplateNameMaxLength = 100;
	public const int JobTemplateDescriptionMaxLength = 500;
	public const int JobTemplatePromptMaxLength = 2000;
	public const int JobGoalPromptMaxLength = 20000;
	public const int JobAgentMessageMaxLength = 4000;
	public const int JobTemplateModelIdMaxLength = 200;
	public const int JobTemplateBranchMaxLength = 250;
	public const int SkillDescriptionMaxLength = 2000;
	public const int ProfileNameMaxLength = 100;
	public const int ProfileDescriptionMaxLength = 500;

	/// <summary>The most copies of one job that can run side by side.</summary>
	public const int JobInstancesMax = 5;

	/// <summary>The longest question a running job can put to one of its helpers.</summary>
	public const int JobHelperQuestionMaxLength = 12000;

	/// <summary>How many questions one run of a job can put to its helpers.</summary>
	public const int JobHelperQuestionsPerRun = 10;

	public const int IdeaDescriptionMaxLength = 8000;
	public const int IdeaSpecificationMaxLength = 20000;
	public const int IdeaPromptTemplateMaxLength = 12000;
	public const int IdeaSuggestionFocusMaxLength = 2000;

	/// <summary>Why the job queue was paused — a short note, not an essay.</summary>
	public const int JobQueuePausedReasonMaxLength = 300;
	public const int IdeaAttachmentMaxCount = 10;
	public const long IdeaAttachmentMaxFileBytes = 15L * 1024 * 1024;
	public const long IdeaAttachmentMaxTotalBytes = 50L * 1024 * 1024;
	public const int IdeaAttachmentFileNameMaxLength = 255;
	public const int IdeaAttachmentContentTypeMaxLength = 200;
	public const int IdeaAttachmentRelativePathMaxLength = 500;

	/// <summary>The most images, such as screenshots, kept from one run's messages.</summary>
	public const int JobScreenshotMaxCount = 100;
	public const int CriticalErrorLogFieldMaxLength = 100;
	public const int CriticalErrorLogMessageMaxLength = 1000;
	public const int CriticalErrorLogDetailsMaxLength = 8000;
	public const int CriticalErrorLogTraceIdMaxLength = 200;
	public const int CriticalErrorLogUrlMaxLength = 2000;
	public const int CriticalErrorLogUserAgentMaxLength = 1000;
	public const int CriticalErrorLogMetadataMaxLength = 4000;
}
