# Updating and backups

## Update

**Settings → Updates** shows the installed version and the newest release on GitHub. VibeSwarm
checks twice a day (turn it off with `Updates__AutoCheck=false`); **Check now** asks straight away.

On an install made by the installer, **Update** installs the new release:

1. It downloads the release's `.tar.gz`, checks its SHA-256 against the digest GitHub publishes
   (or the release's `SHA256SUMS`), unpacks it into a new `versions/<version>` folder, and checks it
   is the version the release says and that this machine has the .NET runtime it needs. Nothing
   in use is touched; a failed check removes the folder and changes nothing.
2. It pauses the job queue and waits for running jobs, and jobs waiting for your answer, to finish.
   You can cancel until then, and the queue resumes.
3. It restarts. The launcher backs up the SQLite database to `backups/`, points `current` at the
   new version and starts it. The new version confirms itself once it is serving, then resumes the
   queue and removes releases older than the previous one.
4. If the new version exits or hasn't finished starting within five minutes, the launcher restores
   the database backup and the previous version and starts that instead. Settings shows what
   happened.

Your `.env`, database and certificate are in `data/` and are never replaced.

The installer works the same way: running it again stages the newest release and restarts the
service through the launcher, so it rolls back too (but doesn't wait for running jobs).

**With MySQL, back the database up yourself first.** VibeSwarm only backs up SQLite, so a rollback
restores the app but not a MySQL database.

## Back up

Copy these two folders. Stop VibeSwarm first, so the database isn't written to halfway through:

| Folder | Holds |
| --- | --- |
| `~/.vibeswarm/data` | Settings (`.env`), the SQLite database and the HTTPS certificate |
| `~/.local/share/VibeSwarm` | The keys that decrypt saved credentials, the SSH key for servers, skills, each project's attachments and screenshots, and a database chosen in Settings |

On macOS the second folder is `~/Library/Application Support/VibeSwarm`, and on Windows
`%LOCALAPPDATA%\VibeSwarm`. Without its keys, saved credentials can't be read and have to be entered
again.

```bash
sudo systemctl stop vibeswarm
tar -czf vibeswarm-backup.tar.gz --exclude=.local/share/VibeSwarm/worktrees -C ~ .vibeswarm/data .local/share/VibeSwarm
sudo systemctl start vibeswarm
```

The backup holds your logins and keys, so keep it private. With MySQL, add a `mysqldump` of the
database. Your projects' code isn't included: it lives in each project's own folder.

## Move to another machine

1. Install your agents and sign in to them, and copy your projects to the same paths.
2. Unpack the backup: `tar -xzf vibeswarm-backup.tar.gz -C ~`.
3. Run the [install command](install.md#linux-and-macos). It keeps the settings and database it finds.

## Go back to an older version

A version that doesn't start is rolled back for you. To leave one that starts but doesn't work for
you, restore the database from before the update, then install the older release. **Anything done since
the update is lost.**

```bash
sudo systemctl stop vibeswarm
ls ~/.vibeswarm/backups        # one folder per update, such as 20270105-101500-0.1.0-to-0.2.0
rm -f ~/.vibeswarm/data/vibeswarm.db-wal ~/.vibeswarm/data/vibeswarm.db-shm
cp ~/.vibeswarm/backups/<folder>/* ~/.vibeswarm/data/
curl -fsSL https://raw.githubusercontent.com/NorthRiverDesign/VibeSwarm/main/install.sh | bash -s -- --version v0.1.0
```

VibeSwarm keeps the last three of these backups.

## Copies the installer didn't set up

A build from source, a hand-copied release and Windows show when a release is out, but update by hand.

**On Linux or macOS**, stop the old copy and move it to the installer's layout once. After that it
updates in one click:

```bash
curl -fsSL https://raw.githubusercontent.com/NorthRiverDesign/VibeSwarm/main/install.sh | bash -s -- --import /path/to/old/folder
```

If you made your own `vibeswarm.service`, remove it first, or the installer leaves it alone and sets up
no service.

**On Windows**, stop VibeSwarm, unzip the new release into a new folder, and copy `.env`,
`vibeswarm.db`, `vibeswarm.db-wal`, `vibeswarm.db-shm` and `vibeswarm.pfx` across from the old one
(whichever of them exist). Start the new
copy, and keep the old folder until you know it works.
