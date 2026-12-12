using VibeSwarm.Shared.Data;

namespace VibeSwarm.Shared.Utilities;

public static class JobScheduleCalculator
{
	public static DateTime CalculateNextRunUtc(JobSchedule schedule, DateTime afterUtc)
		=> CalculateNextRunUtc(schedule, afterUtc, TimeZoneInfo.Utc);

	public static DateTime CalculateNextRunUtc(JobSchedule schedule, DateTime afterUtc, TimeZoneInfo timeZone)
	{
		afterUtc = NormalizeUtc(afterUtc);
		var localAfter = TimeZoneInfo.ConvertTimeFromUtc(afterUtc, timeZone);

		return schedule.Frequency switch
		{
			JobScheduleFrequency.Minutes => CalculateNextMinutesRun(schedule, afterUtc),
			JobScheduleFrequency.Hourly => CalculateNextHourlyRun(schedule, afterUtc, localAfter, timeZone),
			JobScheduleFrequency.Weekly => CalculateNextWeeklyRun(schedule, afterUtc, localAfter, timeZone),
			JobScheduleFrequency.Monthly => CalculateNextMonthlyRun(schedule, afterUtc, localAfter, timeZone),
			_ => CalculateNextDailyRun(schedule, afterUtc, localAfter, timeZone)
		};
	}

	/// <summary>
	/// The times an enabled schedule will run in [<paramref name="fromUtc"/>, <paramref name="toUtc"/>),
	/// starting at its next run and stepping the way the scheduler does. At most
	/// <paramref name="maxRuns"/>, since a schedule every five minutes runs 288 times a day.
	/// </summary>
	public static IEnumerable<DateTime> GetRunsUtc(JobSchedule schedule, DateTime fromUtc, DateTime toUtc, TimeZoneInfo timeZone, int maxRuns = 10_000)
	{
		if (!schedule.IsEnabled)
		{
			yield break;
		}

		fromUtc = NormalizeUtc(fromUtc);
		toUtc = NormalizeUtc(toUtc);
		var run = NormalizeUtc(schedule.NextRunAtUtc);
		if (run < fromUtc)
		{
			run = SkipTo(schedule, run, fromUtc, timeZone);
		}

		for (var count = 0; run < toUtc && count < maxRuns; count++)
		{
			yield return run;
			var next = CalculateNextRunUtc(schedule, run, timeZone);
			if (next <= run)
			{
				yield break;
			}

			run = next;
		}
	}

	/// <summary>The schedule's first run at or after <paramref name="fromUtc"/>, given one before it.</summary>
	private static DateTime SkipTo(JobSchedule schedule, DateTime runUtc, DateTime fromUtc, TimeZoneInfo timeZone)
	{
		if (schedule.Frequency == JobScheduleFrequency.Minutes)
		{
			// An interval keeps its phase from the last run, so step whole intervals.
			var interval = TimeSpan.FromMinutes(Math.Clamp(schedule.IntervalMinutes, 5, 60));
			var steps = (long)Math.Ceiling((fromUtc - runUtc) / interval);
			return runUtc + interval * steps;
		}

		// The other cadences fall on the clock, wherever the last run was.
		return CalculateNextRunUtc(schedule, fromUtc.AddTicks(-1), timeZone);
	}

	private static DateTime CalculateNextMinutesRun(JobSchedule schedule, DateTime afterUtc)
	{
		var interval = Math.Clamp(schedule.IntervalMinutes, 5, 60);
		return afterUtc.AddMinutes(interval);
	}

	private static DateTime CalculateNextHourlyRun(JobSchedule schedule, DateTime afterUtc, DateTime localAfter, TimeZoneInfo timeZone)
	{
		var candidateLocal = BuildLocal(localAfter.Year, localAfter.Month, localAfter.Day, localAfter.Hour, schedule.MinuteUtc);
		var candidateUtc = GetNextUtcCandidate(candidateLocal, timeZone, afterUtc);
		if (candidateUtc > afterUtc)
		{
			return candidateUtc;
		}

		return GetFirstUtcCandidate(candidateLocal.AddHours(1), timeZone);
	}

	private static DateTime CalculateNextDailyRun(JobSchedule schedule, DateTime afterUtc, DateTime localAfter, TimeZoneInfo timeZone)
	{
		var candidateLocal = BuildLocal(localAfter.Year, localAfter.Month, localAfter.Day, schedule.HourUtc, schedule.MinuteUtc);
		var candidateUtc = GetNextUtcCandidate(candidateLocal, timeZone, afterUtc);
		if (candidateUtc > afterUtc)
		{
			return candidateUtc;
		}

		return GetFirstUtcCandidate(candidateLocal.AddDays(1), timeZone);
	}

	private static DateTime CalculateNextWeeklyRun(JobSchedule schedule, DateTime afterUtc, DateTime localAfter, TimeZoneInfo timeZone)
	{
		var dayDifference = ((int)schedule.WeeklyDay - (int)localAfter.DayOfWeek + 7) % 7;
		var candidateDate = localAfter.Date.AddDays(dayDifference);
		var candidateLocal = BuildLocal(candidateDate.Year, candidateDate.Month, candidateDate.Day, schedule.HourUtc, schedule.MinuteUtc);
		var candidateUtc = GetNextUtcCandidate(candidateLocal, timeZone, afterUtc);
		if (candidateUtc > afterUtc)
		{
			return candidateUtc;
		}

		return GetFirstUtcCandidate(candidateLocal.AddDays(7), timeZone);
	}

	private static DateTime CalculateNextMonthlyRun(JobSchedule schedule, DateTime afterUtc, DateTime localAfter, TimeZoneInfo timeZone)
	{
		var candidateLocal = BuildMonthlyCandidate(localAfter.Year, localAfter.Month, schedule);
		var candidateUtc = GetNextUtcCandidate(candidateLocal, timeZone, afterUtc);
		if (candidateUtc > afterUtc)
		{
			return candidateUtc;
		}

		var nextMonth = new DateTime(localAfter.Year, localAfter.Month, 1).AddMonths(1);
		return GetFirstUtcCandidate(BuildMonthlyCandidate(nextMonth.Year, nextMonth.Month, schedule), timeZone);
	}

	private static DateTime BuildMonthlyCandidate(int year, int month, JobSchedule schedule)
	{
		var day = Math.Min(schedule.DayOfMonth, DateTime.DaysInMonth(year, month));
		return BuildLocal(year, month, day, schedule.HourUtc, schedule.MinuteUtc);
	}

	private static DateTime BuildLocal(int year, int month, int day, int hour, int minute)
		=> new(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);

	private static DateTime GetNextUtcCandidate(DateTime localCandidate, TimeZoneInfo timeZone, DateTime afterUtc)
		=> GetUtcCandidates(localCandidate, timeZone).FirstOrDefault(candidate => candidate > afterUtc);

	private static DateTime GetFirstUtcCandidate(DateTime localCandidate, TimeZoneInfo timeZone)
		=> GetUtcCandidates(localCandidate, timeZone)[0];

	private static IReadOnlyList<DateTime> GetUtcCandidates(DateTime localCandidate, TimeZoneInfo timeZone)
	{
		localCandidate = DateTime.SpecifyKind(localCandidate, DateTimeKind.Unspecified);

		if (timeZone.IsInvalidTime(localCandidate))
		{
			var adjustedLocalCandidate = localCandidate;
			for (var minute = 0; minute < 180 && timeZone.IsInvalidTime(adjustedLocalCandidate); minute++)
			{
				adjustedLocalCandidate = adjustedLocalCandidate.AddMinutes(1);
			}

			return [TimeZoneInfo.ConvertTimeToUtc(adjustedLocalCandidate, timeZone)];
		}

		if (timeZone.IsAmbiguousTime(localCandidate))
		{
			return timeZone.GetAmbiguousTimeOffsets(localCandidate)
				.Select(offset => new DateTimeOffset(localCandidate, offset).UtcDateTime)
				.OrderBy(candidate => candidate)
				.ToArray();
		}

		return [TimeZoneInfo.ConvertTimeToUtc(localCandidate, timeZone)];
	}

	private static DateTime NormalizeUtc(DateTime value)
	{
		if (value.Kind == DateTimeKind.Utc)
		{
			return value;
		}

		if (value.Kind == DateTimeKind.Local)
		{
			return value.ToUniversalTime();
		}

		return DateTime.SpecifyKind(value, DateTimeKind.Utc);
	}
}
