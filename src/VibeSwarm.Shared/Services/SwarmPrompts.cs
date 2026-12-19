using System.Text;

namespace VibeSwarm.Shared.Services;

/// <summary>
/// What a swarm tells the provider when it plans more work, and the goal of a polish pass. Planning
/// asks for a batch of independent changes, because each one is built by its own agent at the same
/// time as the others.
/// </summary>
public static class SwarmPrompts
{
	public const string PolishJobTag = "swarm-polish";

	/// <summary>Job.GoalPrompt is capped at 2,000 characters.</summary>
	private const int MaxPolishGoalLength = 2000;

	/// <summary>Keeps the planning context inside the 4,000-character run-context limit.</summary>
	private const int MaxContextLength = 3800;
	private const int MaxRecentWorkItems = 20;
	private const int MaxGoalInPolish = 400;
	private const int MaxGoalInBrief = 600;
	private const int MaxBriefItems = 8;
	private const int MaxInFlightItems = 8;
	private const int MaxBriefTitleLength = 160;

	/// <summary>What a planning round looks for when the swarm has no goal: features most often, polish between.</summary>
	public static string GetFocusArea(int round) => AutoPilotPrompts.GetFocusArea(round);

	/// <param name="inFlight">What the swarm's agents are building in this project right now.</param>
	public static string BuildPlanningContext(string? goal, int round, int agentsAtOnce, IReadOnlyList<AutoPilotWorkItem> recentWork, IReadOnlyList<string>? inFlight = null)
	{
		var sb = new StringBuilder();
		sb.AppendLine(agentsAtOnce > 1
			? $"This plans work for an unattended swarm: up to {agentsAtOnce} coding agents build these ideas at the same time, each in its own copy of the repository, and their commits are combined afterwards. Split the work by area and keep every idea independent of the others: give each one its own files or module, and never two ideas that change the same function, class or screen."
			: "This plans work for an unattended coding agent that builds each idea and commits it before the next one starts.");
		sb.AppendLine("Keep each idea small enough for one session, specific enough to act on, and worth doing. Name the part of the code each idea changes. Mix building with finishing: when recent work left rough edges, include fixing them.");

		if (inFlight is { Count: > 0 })
		{
			sb.AppendLine("Agents are building these right now. Don't suggest them again, and keep every new idea out of the code they change, so the work combines cleanly:");
			foreach (var title in inFlight.Take(MaxInFlightItems))
			{
				sb.AppendLine($"- {Clip(title, MaxBriefTitleLength)}");
			}
		}

		if (string.IsNullOrWhiteSpace(goal))
		{
			sb.AppendLine($"This round, look for {GetFocusArea(round)}. If there is nothing worthwhile there, suggest the best changes elsewhere.");
		}
		else
		{
			sb.AppendLine("Every idea must move the project toward the owner's goal (the focus above). Suggest the next steps toward it, and nothing unrelated. If the goal is already fully met in this repository, reply with no ideas at all.");
		}

		if (recentWork.Count > 0)
		{
			sb.AppendLine("Recent work in this project, newest first. Don't suggest it again or reword it:");
			foreach (var item in recentWork.Take(MaxRecentWorkItems))
			{
				var outcome = item.ChangedNothing ? "already there, nothing to change" : item.Succeeded ? "done" : "failed";
				var line = $"- {outcome}: {AutoPilotPrompts.Shorten(item.Title)}";
				if (sb.Length + line.Length + Environment.NewLine.Length > MaxContextLength)
				{
					break;
				}

				sb.AppendLine(line);
			}
		}

		return sb.ToString().TrimEnd();
	}

	/// <summary>
	/// What an agent is told about the swarm it works in: the goal, what its teammates in the
	/// project are building right now, and what already landed. Agents work in separate copies of
	/// the repository and their commits are combined, so it asks each to stay in its lane.
	/// </summary>
	public static string BuildAgentBrief(string? goal, IReadOnlyList<string> teammates, IReadOnlyList<string> landed)
	{
		var sb = new StringBuilder("## Working in a swarm").AppendLine();
		sb.AppendLine(string.IsNullOrWhiteSpace(goal)
			? "You are one agent in a swarm improving this project."
			: $"You are one agent in a swarm working toward this goal: {Clip(goal.Trim(), MaxGoalInBrief)}");
		sb.AppendLine("Other agents may work in this project at the same time, each in its own copy of the repository. When you finish, VibeSwarm commits your work and combines it with theirs, so edits to the same lines conflict.");

		if (teammates.Count > 0)
		{
			sb.AppendLine().AppendLine("Teammates working right now. Leave their part to them:");
			foreach (var title in teammates.Take(MaxBriefItems))
			{
				sb.AppendLine($"- {Clip(title, MaxBriefTitleLength)}");
			}
		}

		if (landed.Count > 0)
		{
			sb.AppendLine().AppendLine("Already landed in this swarm and in your copy. Build on it; don't redo it:");
			foreach (var title in landed.Take(MaxBriefItems))
			{
				sb.AppendLine($"- {Clip(title, MaxBriefTitleLength)}");
			}
		}

		sb.AppendLine().Append(
			"Do only your idea, and keep the diff tight: no unrelated refactoring, renaming, reformatting or reordering in shared files. " +
			"Put new code in new functions or files where that fits the codebase. If your idea needs a teammate's unfinished part, " +
			"write yours so it fits theirs and leave theirs to them. Fill the details your idea leaves open in the way that best serves the goal.");
		return sb.ToString();
	}

	public static string BuildPolishTitle(int changeCount) =>
		$"Polish the swarm's last {changeCount} change{(changeCount == 1 ? "" : "s")}";

	public static string BuildPolishGoal(IReadOnlyList<string> recentChangeTitles, string? goal)
	{
		var header = new StringBuilder("Polish pass over work a swarm of agents just landed. Don't add features or change what the software does.\n\n");
		if (!string.IsNullOrWhiteSpace(goal))
		{
			header.Append("They were working toward this goal: ").Append(AutoPilotPrompts.Shorten(goal.Length > MaxGoalInPolish ? goal[..MaxGoalInPolish] : goal)).Append("\n\n");
		}

		header.Append("Agents made these changes side by side, newest first:\n");
		const string footer =
			"\nFind the code they touched with git log and git diff, then:\n" +
			"1. Fix bugs, unhandled edge cases and places where the changes don't fit together.\n" +
			"2. Refactor for clarity: remove duplication, dead code and leftovers, and match the surrounding code's patterns and naming.\n" +
			"3. Add or fix tests for the behaviour the changes introduced.\n" +
			"4. Make UI wording and layout consistent where the changes touched them.\n" +
			"If it is all clean already, make the most worthwhile small improvement you can find in that code.";

		var sb = header;
		foreach (var title in recentChangeTitles)
		{
			var line = $"- {AutoPilotPrompts.Shorten(title)}\n";
			if (sb.Length + line.Length + footer.Length > MaxPolishGoalLength)
			{
				break;
			}

			sb.Append(line);
		}

		var goalPrompt = sb.Append(footer).ToString();
		return goalPrompt.Length <= MaxPolishGoalLength ? goalPrompt : goalPrompt[..MaxPolishGoalLength];
	}

	private static string Clip(string text, int maxLength)
	{
		var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
		return line.Length <= maxLength ? line : line[..(maxLength - 1)].TrimEnd() + "…";
	}
}
