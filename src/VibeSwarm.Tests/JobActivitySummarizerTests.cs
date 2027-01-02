using Bunit;
using VibeSwarm.Client.Components.Jobs;
using VibeSwarm.Client.Models;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;

namespace VibeSwarm.Tests;

public sealed class JobActivitySummarizerTests
{
	private static readonly DateTime RunStart = new(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);

	private static JobMessage Tool(string name, string? input, int second = 10) => new()
	{
		Role = MessageRole.ToolUse,
		Content = name,
		ToolName = name,
		ToolInput = input,
		CreatedAt = RunStart.AddSeconds(second)
	};

	private static JobMessage Bash(string command, string? description = null, int second = 10)
		=> Tool("Bash", description == null
			? $$"""{"command":{{System.Text.Json.JsonSerializer.Serialize(command)}}}"""
			: $$"""{"command":{{System.Text.Json.JsonSerializer.Serialize(command)}},"description":{{System.Text.Json.JsonSerializer.Serialize(description)}}}""", second);

	private static JobMessage Said(string text, int second = 10) => new()
	{
		Role = MessageRole.Assistant,
		Content = text,
		CreatedAt = RunStart.AddSeconds(second)
	};

	private static string HeadlineFor(JobMessage message)
		=> JobActivitySummarizer.Summarize([message], JobStatus.Processing, RunStart).Headline;

	[Theory]
	[InlineData("cd /repo && dotnet build -v q && env -u X dotnet test --no-build", "Running tests…")]
	[InlineData("npm run test -- --watch=false", "Running tests…")]
	[InlineData("pytest -q tests/", "Running tests…")]
	[InlineData("npm ci", "Updating dependencies…")]
	[InlineData("dotnet add src/App/App.csproj package Serilog", "Updating dependencies…")]
	[InlineData("composer require laravel/sanctum", "Updating dependencies…")]
	[InlineData("dotnet build -v q 2>&1 | tail -n 20", "Building the project…")]
	[InlineData("cd web && make", "Building the project…")]
	[InlineData("dotnet ef migrations add AddWidgets --context SqliteDbContext", "Updating the database…")]
	[InlineData("git diff --stat", "Reviewing the changes…")]
	[InlineData("cat .git/info/exclude", "Exploring the code…")]
	[InlineData("grep -rn \"Foo\" src | head", "Exploring the code…")]
	[InlineData("curl -s -o /dev/null -w '%{http_code}' http://localhost:5000/", "Checking the running app…")]
	[InlineData("sed -i 's/a/b/' src/App/Components/Header.razor", "Making front-end changes…")]
	[InlineData("python3 - <<'EOF'\np='src/App/Services/Billing.cs'\nopen(p,'w').write(s)\nEOF", "Building out back-end features…")]
	[InlineData("cat > /tmp/probe.sh <<'EOF'\necho hi\nEOF", "Running commands…")]
	[InlineData("./scripts/deploy-it", "Running commands…")]
	[InlineData("timeout 900 npm run -s build > /tmp/build.log 2>&1; tail /tmp/build.log", "Building the project…")]
	[InlineData("sed -n '/Up/,/Down/p' src/App.Web/Data/Migrations/MySql/2026_Add.cs", "Exploring the code…")]
	[InlineData("git ls-files 'app/*.php' | xargs grep -n Foo", "Exploring the code…")]
	[InlineData("python3 - <<'EOF'\np='app/Models/User.php'\nopen(p,'w').write(s)\nEOF\nvendor/bin/pint --dirty", "Building out back-end features…")]
	[InlineData("cat > .vibeswarm/notes.md <<'EOF'\nRun mysql and dotnet test here\nEOF", "Updating the docs…")]
	public void ShellCommands_ReadAsWhatTheyAreFor(string command, string expected)
	{
		Assert.Equal(expected, HeadlineFor(Bash(command, "Some description")));
	}

	[Theory]
	[InlineData("src/App.Client/Pages/Home.razor", "Making front-end changes…")]
	[InlineData("src/App.Client/Pages/Home.razor.cs", "Making front-end changes…")]
	[InlineData("web/src/components/Button.tsx", "Making front-end changes…")]
	[InlineData("src/App.Web/Services/JobService.cs", "Building out back-end features…")]
	[InlineData("app/Http/Controllers/UserController.php", "Building out back-end features…")]
	[InlineData("src/App.Tests/JobServiceTests.cs", "Writing tests…")]
	[InlineData("web/src/components/Button.test.tsx", "Writing tests…")]
	[InlineData("tests/test_billing.py", "Writing tests…")]
	[InlineData("src/App.Web/Data/Migrations/20260101_Add.cs", "Updating the database…")]
	[InlineData("package.json", "Updating dependencies…")]
	[InlineData("src/App.Web/App.Web.csproj", "Updating dependencies…")]
	[InlineData("README.md", "Updating the docs…")]
	[InlineData(".github/workflows/ci.yml", "Adjusting configuration…")]
	public void FileEdits_ReadAsThePartOfTheProjectTheyChange(string path, string expected)
	{
		var input = $$"""{"file_path":"/repo/{{path}}","old_string":"a","new_string":"b"}""";
		Assert.Equal(expected, HeadlineFor(Tool("Edit", input)));
	}

	[Fact]
	public void PatchEdits_ReadTheFileNamedInThePatch()
	{
		var patch = "*** Begin Patch\n*** Update File: src/styles/site.css\n@@\n-a\n+b\n*** End Patch";
		Assert.Equal("Making front-end changes…", HeadlineFor(Tool("apply_patch", patch)));
	}

	[Fact]
	public void OtherTools_ReadAsTheirKind()
	{
		Assert.Equal("Exploring the code…", HeadlineFor(Tool("Read", """{"file_path":"/repo/src/a.cs"}""")));
		Assert.Equal("Exploring the code…", HeadlineFor(Tool("Grep", """{"pattern":"Foo"}""")));
		Assert.Equal("Researching online…", HeadlineFor(Tool("WebSearch", """{"query":"bootstrap 6"}""")));
		Assert.Equal("Checking the app in a browser…", HeadlineFor(Tool("mcp__playwright__browser_navigate", """{"url":"http://localhost"}""")));
		Assert.Equal("Thinking…", HeadlineFor(Said("Let me look at the tests next.")));
	}

	// OpenCode 2 has no webfetch tool and calls MCP tools from the script it gives "execute".
	[Theory]
	[InlineData("""{"code":"const r = await fetch('https://example.com'); return await r.text()"}""", "Researching online…")]
	[InlineData("""{"code":"return await tools.playwright.browser_navigate({url:'http://localhost'})"}""", "Checking the app in a browser…")]
	[InlineData("""{"code":"return await fetch('opencode:///api/session')"}""", "Using tools…")]
	[InlineData("""{"code":"return 1 + 1"}""", "Using tools…")]
	public void OpenCodeScripts_ReadAsWhatTheyCall(string input, string expected)
		=> Assert.Equal(expected, HeadlineFor(Tool("execute", input)));

	[Fact]
	public void Summarize_LeavesOutEarlierRunsAndKeepsTheLastFewStepsOldestFirst()
	{
		var earlier = Bash("npm ci", second: -60);
		earlier.Id = Guid.NewGuid();
		var messages = new List<JobMessage>
		{
			earlier,
			Said("Starting with the layout.", 1),
			Tool("Read", """{"file_path":"/repo/src/Pages/Home.razor"}""", 2),
			new() { Role = MessageRole.ToolResult, Content = "file contents", ToolName = "Read", CreatedAt = RunStart.AddSeconds(3) },
			Tool("Edit", """{"file_path":"/repo/src/Pages/Home.razor","old_string":"a","new_string":"b"}""", 4),
			Bash("dotnet build", "Build the solution", 5),
			Bash("dotnet test", null, 6)
		};

		var snapshot = JobActivitySummarizer.Summarize(messages, JobStatus.Processing, RunStart);

		Assert.Equal("Running tests…", snapshot.Headline);
		Assert.Equal(
			["Read Home.razor", "Edit Home.razor", "Build the solution", "dotnet test"],
			snapshot.RecentLines.Select(line => line.Text));
		Assert.Null(snapshot.Progress);
		Assert.False(snapshot.IsWaitingForUser);
	}

	[Fact]
	public void Summarize_KeysLinesStablySoOnlyNewOnesAnimate()
	{
		var first = new List<JobMessage> { Said("One", 1), Bash("ls", null, 2) };
		var second = new List<JobMessage> { Said("One", 1), Bash("ls", null, 2), Bash("dotnet test", null, 3) };

		var before = JobActivitySummarizer.Summarize(first, JobStatus.Processing, RunStart).RecentLines.Select(line => line.Key);
		var after = JobActivitySummarizer.Summarize(second, JobStatus.Processing, RunStart).RecentLines.Select(line => line.Key).ToList();

		Assert.All(before, key => Assert.Contains(key, after));
	}

	[Fact]
	public void Summarize_SaysWhatTheJobIsWaitingOnBeforeTheAgentSpeaks()
	{
		Assert.Equal("Restoring changes from earlier runs…",
			JobActivitySummarizer.Summarize([], JobStatus.Processing, RunStart, "Restoring changes from earlier runs...").Headline);
		Assert.Equal("Getting started…",
			JobActivitySummarizer.Summarize([], JobStatus.Processing, RunStart, "Running tool: Bash").Headline);
		Assert.Equal("Planning the work…",
			JobActivitySummarizer.Summarize([], JobStatus.Planning, RunStart, "The Lead is planning the job...").Headline);

		var paused = JobActivitySummarizer.Summarize([Said("Which database?", 1)], JobStatus.Paused, RunStart, "Waiting for user input...");
		Assert.Equal("Waiting for your reply…", paused.Headline);
		Assert.True(paused.IsWaitingForUser);
	}

	[Fact]
	public void Summarize_ShowsALaterServerPhaseButNotAnEchoOfTheAgent()
	{
		var messages = new List<JobMessage> { Bash("dotnet test", null, 10) };

		var phase = JobActivitySummarizer.Summarize(messages, JobStatus.Processing, RunStart,
			"Checking the build and tests before review...", RunStart.AddSeconds(40));
		Assert.Equal("Checking the build and tests before review…", phase.Headline);

		var echo = JobActivitySummarizer.Summarize(messages, JobStatus.Processing, RunStart,
			"Running tool: Bash", RunStart.AddSeconds(40));
		Assert.Equal("Running tests…", echo.Headline);

		var step = JobActivitySummarizer.Summarize(messages, JobStatus.Processing, RunStart,
			"Step 2 of 3: Add the API", RunStart.AddSeconds(40));
		Assert.Equal("Running tests…", step.Headline);
	}

	[Fact]
	public void Summarize_DoesNotPromoteASnippetOfTheAgentsTextThatACheckpointResaved()
	{
		var text = "Now I'll wire the toggle into the panel header,\nthen move on to the CSS for the fading trail and finally the tests that cover it.";
		var messages = new List<JobMessage> { Bash("ls", null, 5), Said(text, 10) };
		var snippet = text.ReplaceLineEndings(" ")[..100] + "...";

		var snapshot = JobActivitySummarizer.Summarize(messages, JobStatus.Processing, RunStart, snippet, RunStart.AddSeconds(50));

		Assert.Equal("Thinking…", snapshot.Headline);
	}

	[Fact]
	public void Summarize_KeepsLiveMessagesWhateverTheirClockButDropsSavedOnesFromEarlierRuns()
	{
		var live = Bash("dotnet test", null, -30);
		var saved = Bash("npm ci", null, -60);
		saved.Id = Guid.NewGuid();

		var snapshot = JobActivitySummarizer.Summarize([saved, live], JobStatus.Processing, RunStart);

		Assert.Equal("Running tests…", snapshot.Headline);
		Assert.Single(snapshot.RecentLines);
	}

	[Fact]
	public void SummarizeLiveOutput_ReadsTheServersLinesAsTheJobPageDoes()
	{
		var lines = new List<JobOutputLine>
		{
			new() { Sequence = 1, Content = "[Assistant] The validator is in place; checking the tests next.", Timestamp = RunStart.AddSeconds(5) },
			new() { Sequence = 2, Content = "[Tool] bash: npm test", Timestamp = RunStart.AddSeconds(10) }
		};
		var steps = new List<JobStep>
		{
			new() { Title = "API", Status = JobStepStatus.Done },
			new() { Title = "UI", Status = JobStepStatus.Running }
		};

		var snapshot = JobActivitySummarizer.SummarizeLiveOutput(lines, JobStatus.Processing, RunStart, steps: steps);

		Assert.Equal("Running tests…", snapshot.Headline);
		Assert.Equal("Step 2 of 2", snapshot.Progress?.CountLabel);
	}

	[Fact]
	public void SummarizeLiveOutput_BeforeTheAgentSaysAnything_UsesTheServersNote()
	{
		var snapshot = JobActivitySummarizer.SummarizeLiveOutput([], JobStatus.Started, RunStart, "Preparing the branch...", RunStart.AddSeconds(1));

		Assert.Equal("Preparing the branch…", snapshot.Headline);
		Assert.Null(snapshot.Progress);
	}

	[Fact]
	public void Summarize_MeasuresProgressByATeamJobsSteps()
	{
		var steps = new List<JobStep>
		{
			new() { Title = "Schema", Status = JobStepStatus.Done },
			new() { Title = "API", Status = JobStepStatus.Done },
			new() { Title = "UI", Status = JobStepStatus.Running },
			new() { Title = "Dropped", Status = JobStepStatus.Skipped },
			new() { Title = "Docs", Status = JobStepStatus.Waiting }
		};

		var progress = JobActivitySummarizer.Summarize([], JobStatus.Processing, RunStart, steps: steps).Progress;

		Assert.NotNull(progress);
		Assert.Equal(50, progress.Percent);
		Assert.Equal("UI", progress.Current);
		Assert.Equal("Step 3 of 4", progress.CountLabel);
	}

	[Fact]
	public void Summarize_MeasuresProgressByTheAgentsLatestTodoList()
	{
		var messages = new List<JobMessage>
		{
			Tool("TodoWrite", """{"todos":[{"content":"Old","status":"pending","activeForm":"Old"},{"content":"Older","status":"pending","activeForm":"Older"}]}""", 1),
			Tool("TodoWrite", """{"todos":[{"content":"Add model","status":"completed","activeForm":"Adding model"},{"content":"Run tests","status":"in_progress","activeForm":"Running tests"},{"content":"Docs","status":"pending","activeForm":"Writing docs"},{"content":"Gone","status":"cancelled"}]}""", 2),
			Bash("dotnet test", null, 3)
		};

		var progress = JobActivitySummarizer.Summarize(messages, JobStatus.Processing, RunStart).Progress;

		Assert.NotNull(progress);
		Assert.Equal(1, progress.Done);
		Assert.Equal(3, progress.Total);
		Assert.Equal("Running tests", progress.Current);
		Assert.Equal("1 of 3 done", progress.CountLabel);
	}

	[Fact]
	public void ParseTodoList_ReadsAMarkdownChecklist()
	{
		var progress = JobActivitySummarizer.ParseTodoList("""{"todos":"- [x] Read the code\n- [x] Change it\n- [ ] Test it\n- [ ] Write it up"}""");

		Assert.NotNull(progress);
		Assert.Equal(50, progress.Percent);
		Assert.Equal("Test it", progress.Current);
	}

	[Fact]
	public void ParseTodoList_IgnoresAPlanOfOneOrUnreadableInput()
	{
		Assert.Null(JobActivitySummarizer.ParseTodoList("""{"todos":[{"content":"Only","status":"in_progress"}]}"""));
		Assert.Null(JobActivitySummarizer.ParseTodoList("{not json"));
		Assert.Null(JobActivitySummarizer.ParseTodoList(null));
	}

	[Fact]
	public void Panel_OpensARunningJobOnActivityAndSwitchesToTheFullTranscript()
	{
		using var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Processing)
			.Add(panel => panel.IsJobActive, true)
			.Add(panel => panel.ShowActivityView, true)
			.Add(panel => panel.RunStartedAt, RunStart)
			.Add(panel => panel.Messages, new List<JobMessage>
			{
				Said("Let me run the tests.", 1),
				Bash("dotnet test", "Run the test suite", 2)
			}));

		Assert.Equal("Running tests…", cut.Find(".job-activity-headline").TextContent.Trim());
		Assert.Contains("Run the test suite", cut.Find(".job-activity-trail").TextContent);
		Assert.Empty(cut.FindAll(".job-transcript"));

		cut.FindAll("ul.nav button.nav-link").Single(button => button.TextContent.Trim() == "Messages").Click();

		Assert.NotEmpty(cut.FindAll(".job-transcript"));
		Assert.Empty(cut.FindAll(".job-activity"));
		var saved = Assert.Single(context.JSInterop.Invocations, invocation => invocation.Identifier == "localStorage.setItem");
		Assert.Equal("messages", saved.Arguments[1]);
	}

	[Fact]
	public void Panel_HonoursAStoredChoiceOfTheFullTranscript()
	{
		using var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;
		context.JSInterop.Setup<string?>("localStorage.getItem", "vibeswarm.jobRunningView").SetResult("messages");

		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, JobStatus.Processing)
			.Add(panel => panel.IsJobActive, true)
			.Add(panel => panel.ShowActivityView, true)
			.Add(panel => panel.Messages, new List<JobMessage> { Said("Working on it.", 1) }));

		cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".job-transcript")));
		Assert.Contains("Activity", cut.Find("ul.nav").TextContent);
	}

	[Theory]
	[InlineData(JobStatus.Completed, true)]
	[InlineData(JobStatus.New, true)]
	[InlineData(JobStatus.Processing, false)]
	public void Panel_ShowsTheTranscriptWhenThereIsNoActivityToFollow(JobStatus status, bool showActivityView)
	{
		using var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;

		var active = status is JobStatus.New or JobStatus.Processing;
		var cut = context.Render<JobSessionPanel>(parameters => parameters
			.Add(panel => panel.Status, status)
			.Add(panel => panel.IsJobActive, active)
			.Add(panel => panel.ShowActivityView, showActivityView)
			.Add(panel => panel.Messages, new List<JobMessage> { Said("Done.", 1) }));

		Assert.Empty(cut.FindAll(".job-activity"));
		Assert.DoesNotContain(cut.FindAll("ul.nav button.nav-link"), button => button.TextContent.Trim() == "Activity");
	}

	[Fact]
	public void View_ShowsProgressAndFadesOlderLines()
	{
		using var context = new BunitContext();
		var snapshot = new JobActivitySnapshot("Making front-end changes…", "palette", false,
			new JobActivityProgress(2, 4, "UI", "Step 3 of 4"),
			[
				new JobActivityLine("1", "search", "Read Home.razor"),
				new JobActivityLine("2", "pencil-square", "Edit Home.razor"),
				new JobActivityLine("3", "pencil-square", "Edit site.css")
			]);

		var cut = context.Render<JobActivityView>(parameters => parameters.Add(view => view.Snapshot, snapshot));

		var lines = cut.FindAll(".job-activity-line");
		Assert.Contains("opacity-50", lines[0].ClassName);
		Assert.Contains("opacity-75", lines[1].ClassName);
		Assert.DoesNotContain("opacity", lines[2].ClassName);
		Assert.Equal("50", cut.Find("[role=progressbar]").GetAttribute("aria-valuenow"));
		Assert.Contains("Step 3 of 4", cut.Markup);
		Assert.NotEmpty(cut.FindAll(".vs-swarm"));
		Assert.Equal("Making front-end changes…", cut.Find(".job-activity-headline .vs-working").TextContent);
	}
}
