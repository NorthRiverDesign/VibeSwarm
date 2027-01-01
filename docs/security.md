# Security

A repository can run code on your machine without anyone starting it: a PostCSS or Vite config runs with
every build, a package runs scripts as it installs, a git hook runs with a commit, and an editor or agent
runs what its settings in the repository say. VibeSwarm therefore treats every project as unsafe until you
say it is your own.

## Your own code, and everyone else's

Each project has one switch, **This is my own code**, in its settings and under **⋯ → Safety**.

| | Protected (default) | My own code |
| --- | --- | --- |
| Malware scan before a job | Yes | No |
| Agent, build, tests and git run in a sandbox | Yes | No |
| Install scripts of npm and Yarn packages, during agent runs | Off | On |
| The repository's own agent settings, hooks and MCP servers | Ignored | Used |

Turn it on for code you wrote or trust as much. A repository someone else has worked on isn't that, even
in your own account. Repositories VibeSwarm creates for you start as your own; imported ones never do.

After updating from a version without this, all your projects are protected. The Projects page asks once
which ones are yours.

## The sandbox

On Linux, VibeSwarm runs a protected project's processes with
[bubblewrap](https://github.com/containers/bubblewrap). They can change:

- the project's repositories, except git's config and hooks
- the folder VibeSwarm keeps for the project, with its memory, attachments and screenshots
- a home folder that belongs to that project alone, kept between jobs for package caches
- the sign-in and this project's sessions of the agent that runs the job, so both keep working

They can't see your home folder (SSH keys, tokens, browser profiles, other projects), VibeSwarm's settings
and database file, other processes, or the sockets of Docker, systemd and D-Bus. `sudo` has no effect, and
everything a job started ends with it.

VibeSwarm's own git runs there too, offline. Fetching and pushing need your sign-in, so they see the
machine read-only, without the project's files, and refuse a checkout whose git config could run a program
or misuse the sign-in.

**Requirements.** Install bubblewrap (`sudo apt install bubblewrap`). Without it, jobs on protected
projects wait and say why; they never run unprotected. Ubuntu 24.04 and later also block the user
namespaces it needs: allow them with an AppArmor profile for `bwrap`, or with
`sudo sysctl -w kernel.apparmor_restrict_unprivileged_userns=0`. On macOS and Windows there is no sandbox,
so only projects marked as your own can run.

**Things that behave differently in a protected project:**

- Tools installed in your home folder are visible but read-only. For one kept somewhere unusual, list its
  folder in the `VIBESWARM_SANDBOX_PATHS` environment variable (separated by `:`).
- Private package registries set up in `~/.npmrc` or similar aren't reachable. Attach a credential to the
  project instead.
- Commits aren't signed, and Git LFS files stay pointers.
- Pushing to a remote that is a folder on the same machine is refused, since it runs that folder's hooks.
- Copilot needs its sign-in in a file or a token. When it uses the system keyring, add a GitHub token to
  the provider; a fine-grained one with only the *Copilot Requests* permission is safest.
- Linked projects are readable, not writable.

## The malware scan

Before a job on a protected project starts, VibeSwarm looks through the checkout for the ways malware
gets run: code hidden behind hundreds of spaces or invisible characters, build configs that decode and run
text, install scripts and editor tasks that download programs, scripts posing as fonts or images, and
agent settings that redirect a sign-in. It takes about a second, stays on your machine, uses no model and
runs again only when the commit changes.

- A finding that looks like malware **holds the project's jobs** before any usage is spent, and sends a
  notification. Open **Safety** on the project page to see the code. Allow it if it is harmless; the
  jobs then start by themselves. If the file changes, it is a new finding.
- Files a job changed are scanned again before VibeSwarm commits them, because malware that runs during a
  build often writes itself into other configs. What it finds isn't committed or pushed.
- Auto-deploy skips a project that is held.

**Asking a model.** *Ask a model* sends the flagged excerpts to the inference model assigned to
`security-review`, or to a default one; without inference, to a Claude or Copilot provider, which spends
usage. It is there to explain. It can't lift a hold, because code can contain text written to persuade it.
That is also why a model isn't the first line of defence: it costs usage on every job, misses payloads it
isn't shown, and can be talked round, while the sandbox holds whatever the code says.

## What this doesn't cover

- **A sandbox has the internet and what you give the job.** Malware in a build can read the project's own
  files, the sign-in of the provider that runs the job, and any credentials or environment logins you
  attached, and send them out. It can also reach services listening on the same machine or network.
- **The scan finds known tricks.** Passing it is not proof that code is safe.
- **It protects this machine, not others.** Look through what a job changed before you run it elsewhere,
  and don't open an untrusted repository in an editor that runs its tasks.
- **Dependencies** aren't scanned, though they run in the sandbox like everything else.
- **New files in `~/.claude`.** Claude Code's sign-in only renews when that folder is shared. Its settings,
  hooks, skills, sessions and everything else known are read-only or replaced by the project's own, but
  malware could add a file under a new name there. To hold its known files read-only, VibeSwarm creates
  the missing ones empty. If you keep some of them as links, a job shares only the sign-in file, and can be
  signed out when another session renews it.

If you find malware, don't mark the project as your own to get past it. Clean the repository from a commit
before the infection, and change any secret that was on a machine where it was built.
