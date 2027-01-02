# Agents

VibeSwarm runs the CLI coding agents installed on its host.

## Supported agents

| Agent          | CLI Command | Verified against | Minimum | Install                                           |
| -------------- | ----------- | ---------------- | ------- | ------------------------------------------------- |
| Claude Code    | `claude`    | 2.1.358          | 2.0.0   | [claude.ai/code](https://claude.ai/code)          |
| OpenCode       | `opencode`  | 2.6.7            | 1.0.0   | [opencode.ai](https://opencode.ai)                |
| GitHub Copilot | `copilot`   | 1.0.129          | 1.0.0   | [copilot CLI](https://docs.github.com/en/copilot) |

Agents are **auto-detected** at startup. If a supported CLI tool is on your PATH, VibeSwarm registers it as a provider automatically.

## CLI version reference

These CLIs change fast. `ProviderVersionReference` (in `src/VibeSwarm.Shared/Providers/`) is the
single source of truth for the release each integration was built and verified against — last
reviewed **2026-12-26**. Newer CLI features are version-gated, so an older CLI keeps working
with those features switched off rather than failing.

At startup VibeSwarm compares each detected CLI against this reference and logs the result:
a warning when the CLI is below the supported minimum, and an informational line when it is
older or newer than the verified release. When re-verifying against a new CLI, update that
file so the gap between "what we tested" and "what is installed" stays visible.

## CLI notices

The CLIs announce changes in passing: a feature being retired, or an option they stop
accepting. VibeSwarm watches for these and lists them on the **Providers** page, under the CLI
that said them, until you dismiss them:

- **During every job** it reads the CLI's own channels: stderr (refused options such as
  `unknown option '--advisor'`, and deprecation warnings) and stream events that carry no model or
  tool text (Copilot's `session.warning`, OpenCode's `error`, and any Claude Code `system` event
  type it doesn't already know). The agent's messages and tool output are never read, since the
  code it works on mentions deprecations all the time.
- **Claude Code's own notices** may not reach headless output at all. "Advisor is deprecated and
  turns off on 2027-01-05" (2.1.353) turned up in no stored job output or session transcript.
  Claude Code files each notice it has shown under `seenNotifications` in `~/.claude.json`, shared
  by jobs and your own sessions on the host, and VibeSwarm lists the ones that name a retirement.

Each notice is kept once per CLI, with when it was first and last seen, the CLI version and the
last job that carried it.

## Usage limits

Claude Code and GitHub Copilot meter usage against a subscription; VibeSwarm tracks both and
pauses work when a window is exhausted.

- **Claude Code** reports limits as structured `rate_limit_event` messages during a normal
  headless run. VibeSwarm reads the rolling **5-hour** (shown as Session) and **7-day**
  (shown as Weekly) windows, plus whichever limit is currently binding. Warnings printed to
  stderr are parsed as a fallback.
- **GitHub Copilot** meters premium requests and, increasingly, **GitHub AI Credits**.
  VibeSwarm reads the structured usage report written by `--usage-output-file` where the CLI
  supports it, and otherwise falls back to parsing the session summary on stderr.
- **OpenCode** has no quota of its own — metering belongs to whichever model provider you
  configure. Self-hosted open-source models (Ollama, LM Studio, llama.cpp, vLLM and similar)
  are reported as **Unmetered**: no meter is drawn, and they are never paused for exhaustion,
  since there is no window to wait for.

## Claude Code models and advisor

Claude Code providers offer the CLI's aliases (`sonnet`, `opus`, `haiku`, `fable`), which always
run the newest model of each line, followed by pinned model IDs. The list ships with VibeSwarm and
is refreshed shortly after each start, so new models appear without a manual refresh.

A Claude Code provider can also name an **Advisor** (`--advisor`): a stronger model the agent
consults at hard moments, billed at that model's rate. It applies to every run of the provider
(jobs, planning, review and ideas). Claude Code skips an advisor weaker than the run's model,
and skips Fable until it has been enabled once in an interactive session. Leave it unset to use
Claude Code's own `advisorModel` setting, or pick Off to turn it off for that provider.

Claude Code turns the advisor off on **January 5, 2027** and recommends one strong model instead.
From January 6 (UTC) VibeSwarm stops passing `--advisor` and hides the setting.

Opus 5.6 and Sonnet 5.6 run at medium effort unless the profile or provider sets a level. Opus 5.6
also needs 30-day data retention: an organization with zero data retention should pick the pinned
`claude-opus-5-5`.

## Browser for agents

Agents can open, click through and screenshot the web apps they build. Every job gets the
[Playwright MCP](https://github.com/microsoft/playwright-mcp) server, driving a headless
Chromium on the host, whether Claude Code, Copilot or OpenCode runs it. Set it up under
**Settings > General > Browser for agents**: it shows whether Node.js and Chromium are
installed, and **Install Playwright and Chromium** installs whatever is missing. Chromium goes
into Playwright's shared cache (`~/.cache/ms-playwright` on Linux), with its system libraries
when VibeSwarm can use `sudo` without a password. A system Chromium (such as Debian's
`chromium` package on a Raspberry Pi) works too. Turn off **Give every job a browser** to keep
it to projects with a web environment and jobs given a credential.

Screenshots an agent takes or opens show in the job's **Messages** tab; tap one to see it full
size, then use **Previous** and **Next** or the arrow keys to go through the rest. They are saved
with the job, in the project's [folder outside your repositories](projects.md#project-memory-and-session-files), and deleted with it. Turn off
**Settings > General > Keep screenshots** to show them only while a job runs.
