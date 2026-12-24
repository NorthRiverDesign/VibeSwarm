using VibeSwarm.Shared.Data;

namespace VibeSwarm.Shared.Utilities;

/// <summary>When a project that deploys itself on a schedule does so.</summary>
public static class AutoDeploySchedule
{
	/// <summary>The cadences offered. A deploy every few minutes is what <see cref="AutoDeployTrigger.AfterJobs"/> is for.</summary>
	public static readonly IReadOnlyList<JobScheduleFrequency> Frequencies =
		[JobScheduleFrequency.Hourly, JobScheduleFrequency.Daily, JobScheduleFrequency.Weekly];

	/// <summary>Whether the project has the two branches a deploy goes between.</summary>
	public static bool HasReleaseBranches(Project project)
		=> !string.IsNullOrWhiteSpace(project.DevelopmentBranch) && !string.IsNullOrWhiteSpace(project.ReleaseBranch);

	/// <summary>The first scheduled deploy after <paramref name="afterUtc"/>, however many were missed before it.</summary>
	public static DateTime CalculateNextRunUtc(Project project, DateTime afterUtc, TimeZoneInfo timeZone)
		=> JobScheduleCalculator.CalculateNextRunUtc(
			new JobSchedule
			{
				Frequency = project.AutoDeployFrequency,
				HourUtc = project.AutoDeployHour,
				MinuteUtc = project.AutoDeployMinute,
				WeeklyDay = project.AutoDeployWeeklyDay
			},
			afterUtc,
			timeZone);
}
