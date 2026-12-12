using Bunit;
using VibeSwarm.Client.Components.Scheduler;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Utilities;

namespace VibeSwarm.Tests;

public sealed class ScheduleCalendarTests
{
	private static readonly TimeZoneInfo NewYork = DateTimeHelper.ResolveTimeZone("America/New_York");

	// Saturday, December 12, 2026 at 10:00 in New York.
	private static readonly DateTime Now = new(2026, 12, 12, 15, 0, 0, DateTimeKind.Utc);

	[Fact]
	public void Calendar_MarksEachDaysRuns_AndListsTheTappedDay()
	{
		using var context = new BunitContext();
		var project = new Project { Id = Guid.NewGuid(), Name = "Repo", WorkingPath = "/tmp/repo" };
		var everyHalfHour = new JobSchedule
		{
			Id = Guid.NewGuid(),
			Project = project,
			Prompt = "watch the queue",
			Frequency = JobScheduleFrequency.Minutes,
			IntervalMinutes = 30,
			NextRunAtUtc = Now.AddMinutes(30)
		};
		var daily = new JobSchedule
		{
			Id = Guid.NewGuid(),
			Project = project,
			Prompt = "update dependencies",
			Frequency = JobScheduleFrequency.Daily,
			HourUtc = 9,
			NextRunAtUtc = new DateTime(2026, 12, 13, 14, 0, 0, DateTimeKind.Utc)
		};
		var ideas = new JobSchedule
		{
			Id = Guid.NewGuid(),
			Project = project,
			ScheduleType = JobScheduleType.GenerateIdeas,
			IdeaCount = 3,
			Frequency = JobScheduleFrequency.Weekly,
			WeeklyDay = DayOfWeek.Monday,
			HourUtc = 8,
			NextRunAtUtc = new DateTime(2026, 12, 14, 13, 0, 0, DateTimeKind.Utc)
		};
		var paused = new JobSchedule
		{
			Id = Guid.NewGuid(),
			Project = project,
			Prompt = "paused cleanup",
			Frequency = JobScheduleFrequency.Daily,
			IsEnabled = false,
			NextRunAtUtc = new DateTime(2026, 12, 13, 14, 0, 0, DateTimeKind.Utc)
		};

		var cut = context.Render<ScheduleCalendar>(parameters => parameters
			.Add(component => component.Schedules, [everyHalfHour, daily, ideas, paused])
			.Add(component => component.TimeZone, NewYork)
			.Add(component => component.NowUtc, Now));

		Assert.Contains("December 2026", cut.Markup);
		Assert.Equal(31, cut.FindAll("button.schedule-calendar-day").Count);

		// Today opens selected, with its runs from now until midnight in the app's zone.
		var today = Day(cut, "Saturday, December 12");
		Assert.Equal("true", today.GetAttribute("aria-pressed"));
		Assert.Contains("Today, December 12", cut.Markup);
		Assert.Contains("Repo · 27 runs, 10:30 AM – 11:30 PM", cut.Markup);
		Assert.DoesNotContain("update dependencies", cut.Markup);

		// Days before today have nothing left to run; Monday carries a dot for each schedule, ideas in violet.
		Assert.Empty(Day(cut, "Friday, December 11").QuerySelectorAll(".schedule-calendar-dot"));
		var monday = Day(cut, "Monday, December 14");
		Assert.Equal(3, monday.QuerySelectorAll(".schedule-calendar-dot").Length);
		Assert.Single(monday.QuerySelectorAll(".bg-data-violet"));
		Assert.Contains("50 scheduled runs", monday.GetAttribute("aria-label"));

		monday.Click();

		Assert.Contains("Monday, December 14", cut.Markup);
		Assert.Contains("Generate 3 ideas", cut.Markup);
		Assert.Contains("Repo · 9:00 AM", cut.Markup);
		Assert.Contains("Repo · 8:00 AM", cut.Markup);
		Assert.DoesNotContain("paused cleanup", cut.Markup);
	}

	[Fact]
	public void Calendar_PagesAheadAYearAndBackToToday()
	{
		using var context = new BunitContext();
		var monthly = new JobSchedule
		{
			Id = Guid.NewGuid(),
			Project = new Project { Id = Guid.NewGuid(), Name = "Repo", WorkingPath = "/tmp/repo" },
			Prompt = "monthly audit",
			Frequency = JobScheduleFrequency.Monthly,
			DayOfMonth = 31,
			HourUtc = 12,
			NextRunAtUtc = new DateTime(2026, 12, 31, 17, 0, 0, DateTimeKind.Utc)
		};

		var cut = context.Render<ScheduleCalendar>(parameters => parameters
			.Add(component => component.Schedules, [monthly])
			.Add(component => component.TimeZone, NewYork)
			.Add(component => component.NowUtc, Now));

		Assert.True(cut.Find("button[aria-label='Previous month']").HasAttribute("disabled"));
		Assert.DoesNotContain(">Today<", cut.Markup);
		Assert.Contains("Nothing scheduled.", cut.Markup);

		cut.Find("button[aria-label='Next month']").Click();
		cut.Find("button[aria-label='Next month']").Click();

		// February has no 31st, so the run falls on its last day.
		Assert.Contains("February 2027", cut.Markup);
		Assert.Equal(28, cut.FindAll("button.schedule-calendar-day").Count);
		Assert.Single(Day(cut, "Sunday, February 28").QuerySelectorAll(".schedule-calendar-dot"));

		for (var month = 2; month < ScheduleCalendar.MonthsAhead; month++)
		{
			cut.Find("button[aria-label='Next month']").Click();
		}

		Assert.Contains("December 2027", cut.Markup);
		Assert.True(cut.Find("button[aria-label='Next month']").HasAttribute("disabled"));

		cut.FindAll("button").Single(button => button.TextContent.Trim() == "Today").Click();

		Assert.Contains("December 2026", cut.Markup);
		Assert.Equal("true", Day(cut, "Saturday, December 12").GetAttribute("aria-pressed"));
	}

	private static AngleSharp.Dom.IElement Day(IRenderedComponent<ScheduleCalendar> cut, string date)
		=> cut.FindAll("button.schedule-calendar-day").Single(button => button.GetAttribute("aria-label")!.StartsWith(date, StringComparison.Ordinal));
}
