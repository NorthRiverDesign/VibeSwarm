# Projects

What jobs know about a project, what they can reach, and how their work ships.

New projects are protected: their code is scanned for malware and runs in a sandbox. Turn on **This is my own
code** for projects you wrote. See [Security](security.md).

## Several repositories

A project works on at least one repository: its **working folder**. Add others under **More
repositories** in the project's settings, when what you build is spread over several, such as an
app and its API. Pick a folder on this machine, or name a GitHub repository to have it cloned there.
Each has its own branch, and its own build and test commands under **Build verification**.

With one repository, jobs start in it. With two or more, each job and idea has a checkbox per
repository, all ticked to begin with. The job starts in a folder outside them all that links to the
ones you left ticked, so the agent can see and change everything together. It is told to leave the
others as they are.

When the job finishes, VibeSwarm checks, commits and pushes each repository it changed. If the build
or tests fail in one, none of them is committed, and a follow-up carries on from the work in all of
them. A job on a branch of its own works on a branch of that name in each, and a pull request job
opens one in each. The job's page lists what happened in every repository, and the project's page
switches between them under the title.

These use the working folder only:

- side-by-side instances, and jobs that merge a branch
- the development and release branches, **Deploy** and auto-deploy
- suggested ideas, and the Lead's reviews of the project

Two projects can share a repository. Their jobs then take turns.

## Project memory and session files

Each agent keeps its own memory in its own place, so VibeSwarm keeps one **project memory**
that every agent shares. Edit it under **Instructions and memory** in a project's settings
(up to 50,000 characters). Before each job VibeSwarm writes it to a file, tells the agent to read
it and add lasting lessons (not progress, plans or todo lists), and saves the agent's edits back to
the project when the job ends.

That file, attachments and screenshots are in a folder VibeSwarm keeps for each project outside
your repositories: `~/.local/share/VibeSwarm/projects` on Linux, and `projects` in VibeSwarm's
[data folder](updating.md#back-up) elsewhere. Deleting a project deletes its folder, never a
repository.

Session files never reach your commits. At every job start VibeSwarm lists the agents' own
folders and files (`.vibeswarm/`, `.claude/`, `.opencode/`, `.copilot/`, `CLAUDE.local.md`,
`tasks/todo.md`), Playwright and test output, logs and temp files in the repository's
`.git/info/exclude`. That file is local to your clone, so your `.gitignore` is never changed,
and a run that only leaves such files behind doesn't count as a code change. Agents are also
told to keep plans, todo lists and scratch work out of the repository.

## Environments

A project's **Environments** tell jobs where the app really runs: deployed URLs, release pages,
databases and the servers behind them. Each job gets them in its prompt and as `APP_<NAME>_*`
shell variables. Logins sit in the variables; only a web app's login is written into the prompt,
since it gets typed into a browser.

If a login asks for an authenticator (TOTP) code, paste its **2FA key**: the Base32 setup key or
`otpauth://` link. A key the app's database keeps as plain Base32 can be pasted as is; one it
encrypts must be decrypted first (or use the key shown at setup). Jobs get `APP_<NAME>_TOTP`, a
command that asks VibeSwarm for the current code, so they can get past 2FA on an admin login. The
key is stored encrypted and never reaches the agent; only the short-lived codes do. SMS, email and
push sign-ins aren't covered.

Add a **Server (SSH)** environment (`ssh://deploy@server.example.com`) to let jobs read
production's logs, service status and config, or query its database from that host with the
app's own settings, instead of guessing from the code. The server's secrets stay on the server:
**Create key** makes an SSH key for VibeSwarm on this machine, and you add its public half to
the server's `~/.ssh/authorized_keys`. Every job on this machine can use that key, so add it for
a dedicated user that can read logs and config but not change the server. Jobs get `APP_<NAME>_SSH`, an ssh command that uses the
key and never waits on a prompt. **Check access** reaches any environment the way a job would
and saves a new server's host key. A **Set up local environment** job then matches the
deployed server: its runtime and service versions, and the names of its settings, never their
values.

## Credentials

**Credentials** (under More, or Configure in the sidebar) are logins for outside services that
jobs can use on your behalf: a hosting panel such as Laravel Forge, a DNS provider, an admin site.
Each holds an address, a username, and optionally a password, a 2FA key and an API token, all
stored encrypted; the editor shows only whether a secret is saved. A credential isn't tied to one
project. Tick the projects whose jobs always get it, or pick it for a single job under
**Credentials** in **Create job** (a job's pick replaces its project's).

A job given a credential sees it in a `<credentials>` block of its prompt: name, address, username
and notes, never the password or token. They reach it as `CRED_<NAME>_URL`, `_USERNAME`,
`_PASSWORD` and `_TOKEN` shell variables, for CLIs and APIs, and as Playwright MCP secrets: the
agent types `CRED_<NAME>_PASSWORD` into a sign-in form, the browser fills in the real value, and
pages show it masked. A 2FA key works as it does for environments: `CRED_<NAME>_TOTP` prints the
current code, and the key never leaves VibeSwarm. Each credential records the job that last used
it, and a job lists the credentials it was given.

The agent acts as you on that service, and what it changes there is real. Give a credential only
to jobs and projects you trust with the account, and use notes to say what jobs may change. An
agent can still print a variable it was given, so a credential is only as safe as the jobs it
goes to. Database exports leave credentials out.

## Development and release branches

To batch changes and ship them when you choose, set a **Development branch** and a
**Release branch** under **When a job finishes** in a project's settings. Jobs then work on the
development branch, and the project gets a **Release** tab listing the changes that are
waiting. **Deploy** merges the development branch, as it is on origin, into the release
branch and pushes it, so your CI/CD can ship it from there.

If the release branch has changes of its own that conflict, such as a hotfix, nothing is
pushed. VibeSwarm queues a job instead: it merges the release branch into the development
branch and leaves the conflicts for a provider to resolve, and the result is committed as a
merge only once no conflict markers remain. When that job finishes, press **Deploy** again.

The **Deployments** page lists every project with changes waiting, with its newest commits under
its name. **Deploy all** sends them all out, one after another, and keeps going if you close the page.

Turn on **Auto-deploy** in the same settings to have a project deploy by itself:

- **After jobs finish** deploys once a job has completed and the project has nothing left queued,
  running or waiting for an answer, so a batch of jobs (or a whole Start all) ships as one release.
  Auto-pilot and swarms queue work in rounds, so theirs can ship in several.
- **On a schedule** deploys whatever is waiting, hourly, daily or weekly, in the time zone set in
  Settings.

Only work pushed to origin deploys, so set **Auto-commit** to commit and push. After conflicts,
auto-deploy finishes the deploy once the job has resolved them. If they come back it queues no
second job: the Deployments page says so, and pressing **Deploy** there queues another. A deploy
that fails, such as when origin can't be reached, is tried again after 30 minutes.

## System metrics

On a Linux host the dashboard shows how busy the machine is, and what each running job and
project uses of it: CPU, memory and network, refreshed every five seconds while the page is open.
CPU is a share of all cores together, for the host and for jobs, so the two compare directly. A
running job's CPU and memory also show on its project's row in the projects list, and all its figures
at the top of its own page.

A job's figures cover its CLI and everything the CLI started, found by the `VIBESWARM_JOB_ID`
variable each CLI run gets. A build server that stays in the background counts for the job that
started it, even when a later job's build uses it. Jobs on an SDK connection show no figures. Network counts TCP
traffic with other machines and needs `ss` (iproute2); connections that open and close between two
readings are missed.
