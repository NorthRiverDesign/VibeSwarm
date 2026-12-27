# Installing VibeSwarm

Every way to install and run VibeSwarm. To update a copy you already have, see [Updating and backups](updating.md).

## Linux and macOS

```bash
curl -fsSL https://raw.githubusercontent.com/NorthRiverDesign/VibeSwarm/main/install.sh | bash
```

Run it as the user whose agent CLIs (`claude`, `copilot`, `opencode`) VibeSwarm should drive, not as
root. The installer:

- downloads the newest release and checks its SHA-256 against the release's `SHA256SUMS`;
- adds the ASP.NET Core runtime the release needs if this machine doesn't have it, inside the
  install folder (nothing system-wide);
- on Linux with systemd, sets up a `vibeswarm` service that starts with the machine and runs as you
  (sudo asks for your password once);
- prints the address to open. **Create your admin account straight away**: until you do, anyone who
  can reach that address can create it.

The app, your settings and the database live in `~/.vibeswarm`:

```
~/.vibeswarm/
├── launcher.sh      # what the service runs; applies updates and rolls back failed ones
├── current -> versions/1.4.0
├── versions/        # one folder per release, never edited once installed
├── data/            # .env, vibeswarm.db and the HTTPS certificate: your settings and data
├── backups/         # the SQLite database as it was before each update
├── state/           # what the launcher and the app tell each other during an update
└── dotnet/          # the .NET runtime, only when the installer had to add it
```

Encryption and SSH keys, skills and a database chosen in Settings are kept in `~/.local/share/VibeSwarm`
(`~/Library/Application Support/VibeSwarm` on macOS). [Back up](updating.md#back-up) both folders.

Options go after `bash -s --` when piped, for example `curl -fsSL …/install.sh | bash -s -- --port 8080`:

| Option | |
| --- | --- |
| `--port 8080` | Port for a new install (default 5000) |
| `--dir PATH` | Install somewhere other than `~/.vibeswarm` |
| `--version v1.2.0` | A specific release instead of the newest |
| `--no-service` | Skip systemd; start it with `bash ~/.vibeswarm/launcher.sh` |
| `--import PATH` | Bring `.env`, `vibeswarm.db` and the certificate over from an older install |
| `--uninstall` | Remove the service and app, keeping `data/` (add `--purge` to delete it too) |

Running the installer again is safe: it repairs the launcher and service and installs a newer
release if there is one, keeping `data/` as it is. Logs: `journalctl -u vibeswarm -f`.

`--purge` leaves `~/.local/share/VibeSwarm` in place. Delete that folder too to remove everything.

On macOS, or with `--no-service`, nothing starts by itself: run `bash ~/.vibeswarm/launcher.sh` and
leave it running.

## Windows

1. Download the `.zip` from [Releases](https://github.com/NorthRiverDesign/VibeSwarm/releases) and unzip it.
2. Install the [ASP.NET Core 10 runtime](https://dotnet.microsoft.com/download/dotnet/10.0).
3. Run `dotnet VibeSwarm.Web.dll` in the unzipped folder and open **http://localhost:5000**.

Your settings (`.env`) and database (`vibeswarm.db`) are kept in that folder.

To run it as a service with [NSSM](https://nssm.cc):

```powershell
nssm install VibeSwarm "C:\Program Files\dotnet\dotnet.exe" "C:\path\to\VibeSwarm\VibeSwarm.Web.dll"
nssm set VibeSwarm AppDirectory "C:\path\to\VibeSwarm"
nssm start VibeSwarm
```

## Run from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
git clone https://github.com/NorthRiverDesign/VibeSwarm.git
cd VibeSwarm
dotnet run --project src/VibeSwarm.Web
```

The default setup uses SQLite and the browser-based setup wizard, so you can start the app without
creating a config file first. Copy `src/VibeSwarm.Web/.env.example` to `.env` only when you want to
change ports, pre-create the first admin account, or switch databases.

On start the app runs database migrations, detects installed CLI agents and listens on
**http://localhost:5000**. On first launch you are sent to a setup wizard to create your admin
account. For automated deployments, set `DEFAULT_ADMIN_PASS` and optionally `DEFAULT_ADMIN_USER`
in `.env` before starting.

A build from source reports itself as "Built from source" and is never offered a release update:
update it with `git pull` and publish again.

More on building and testing is in [Development](development.md).

## Your own systemd service

The installer sets up the service for you. To run a copy you published yourself under systemd,
create `/etc/systemd/system/vibeswarm.service`. Run it as the user whose agent CLIs are signed in,
and give it that user's `HOME` and `PATH`, or the CLIs won't be found:

```ini
[Unit]
Description=VibeSwarm
After=network-online.target
Wants=network-online.target

[Service]
Type=simple
User=you
WorkingDirectory=/home/you/vibeswarm
ExecStart=/usr/bin/dotnet /home/you/vibeswarm/VibeSwarm.Web.dll
Restart=always
RestartSec=10
TimeoutStopSec=90
Environment=HOME=/home/you
Environment=PATH=/home/you/.local/bin:/usr/local/bin:/usr/bin:/bin
Environment=ASPNETCORE_ENVIRONMENT=Production

[Install]
WantedBy=multi-user.target
```

```bash
sudo systemctl daemon-reload
sudo systemctl enable --now vibeswarm
```

The `.env` and the SQLite database sit in the working directory, so publishing a new build over
that folder keeps them. One-click updates need the installer's layout.
