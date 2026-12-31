[<img src="./src/VibeSwarm.Client/wwwroot/img/logo_color.png" alt="VibeSwarm - AI Agent Orchestrator" width="200" />](https://github.com/NorthRiverDesign/VibeSwarm)

# VibeSwarm

A self-hosted web app that runs AI coding agents on your projects. Queue ideas from your phone or
desktop; VibeSwarm has an agent build each one, then commits the result.

- **Runs on your hardware**: a Raspberry Pi, VPS, laptop or cloud instance.
- **Uses the agents you already have**: [Claude Code](https://claude.ai/code),
  [GitHub Copilot](https://docs.github.com/en/copilot) and [OpenCode](https://opencode.ai), signed in
  with your own accounts.
- **Updates in one click**, keeping your settings and data.

## Install

You need Linux or macOS, Git, and at least one of those agents installed and signed in. Run this as
the user who uses the agent, not as root:

```bash
curl -fsSL https://raw.githubusercontent.com/NorthRiverDesign/VibeSwarm/main/install.sh | bash
```

On Linux it then runs as a service; on macOS, start it with the command it prints. Open the address it
shows (usually **http://localhost:5000**) and **create your admin account straight away**: until you do,
anyone who can reach that address can create it. Then add a project and give it its first job.

On Windows, or to change the port or folder, see [Installing](docs/install.md).

## Update

Open **Settings > Updates** and press **Update**, or run the install command again.

Your settings and database are kept. VibeSwarm backs up its SQLite database first, and goes back to the
version you had if the new one doesn't start. See [Updating and backups](docs/updating.md), including
what to do first if you use MySQL.

## Documentation

- [Installing](docs/install.md): installer options, Windows, running from source, uninstalling
- [Updating and backups](docs/updating.md): how updates work, backing up, moving to another machine
- [Configuration](docs/configuration.md): settings file, MySQL, HTTPS, security
- [Security](docs/security.md): how VibeSwarm protects you from untrusted code
- [Agents](docs/agents.md): supported versions, usage limits, models, a browser for agents
- [Projects](docs/projects.md): environments, credentials, memory, release branches
- [Profiles and the team](docs/team.md): who plans, builds and reviews each job
- [Troubleshooting](docs/troubleshooting.md)
- [Development](docs/development.md): building, testing and [migrations](docs/development.md#migrations)
- [Releasing](docs/releasing.md): publishing a new version

[Changelog](CHANGELOG.md) · [Releases](https://github.com/NorthRiverDesign/VibeSwarm/releases)

## Before you use it

Agents run commands and change files on the machine VibeSwarm runs on. It is for experienced developers
who accept that risk, and it comes with **no warranty**. Code you haven't marked as your own is scanned and
runs in a sandbox on Linux ([Security](docs/security.md)). You are responsible for reviewing what agents
produce and for following your AI providers' terms.

VibeSwarm is open source under the MIT license, from North River Design LLC. See
[License, warranty and contributions](docs/terms.md). To report a problem, open a
[GitHub issue](https://github.com/NorthRiverDesign/VibeSwarm/issues).

VibeSwarm is free. If you like it, you can
[donate to North River Design](https://donate.stripe.com/3cI00i3SM2X88w55uGaZi00). Thank you!
