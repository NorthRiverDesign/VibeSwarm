# Configuration

## Settings file

The `.env` file is the **only** configuration you need, and every setting in it is optional. An installed copy reads `~/.vibeswarm/data/.env`; from source, place it in the repo root or in `src/VibeSwarm.Web/`.

| Variable                     | Default                                        | Description                                              |
| ---------------------------- | ---------------------------------------------- | -------------------------------------------------------- |
| `ASPNETCORE_URLS`            | `http://localhost:5000`                        | Bind addresses. Use `0.0.0.0` for remote access. `https://` ones need HTTPS on in Settings. |
| `DEFAULT_ADMIN_USER`         | `admin` when only a password is provided       | Optional admin username for automated setup.             |
| `DEFAULT_ADMIN_PASS`         | _(empty — setup wizard)_                       | Admin password. Min 8 chars, upper + lower + digit.      |
| `DATABASE_PROVIDER`          | `sqlite`                                       | Database engine: `sqlite` or `mysql`.                    |
| `ConnectionStrings__Default` | `Data Source=vibeswarm.db`                     | Connection string for the chosen provider.               |
| `Updates__AutoCheck`         | `true`                                         | Look for a new release twice a day.                      |
| `Updates__IncludePrereleases`| `false`                                        | Offer pre-releases (`v1.3.0-beta.1`) too.                |
| `Updates__Repository`        | `NorthRiverDesign/VibeSwarm`                   | The GitHub repository releases come from (for forks).    |
| `VIBESWARM_SANDBOX_PATHS`    | _(empty)_                                      | More tool folders a [protected project](security.md) may read, separated by `:`. |

You can also set these as system environment variables instead of using `.env`.

Restart VibeSwarm after changing the file.

## Database

**SQLite (default)** — zero configuration. The file `vibeswarm.db` is created in the data folder of an
installed copy (`~/.vibeswarm/data`), or in the folder you start the app from.

Migrations run automatically on startup and build the schema from empty, so a new install
works on either provider with no manual setup.

**MySQL:**

```bash
DATABASE_PROVIDER=mysql
ConnectionStrings__Default=Server=localhost;Database=vibeswarm;User=vibeswarm;Password=secret
```

Provider aliases are supported: `mariadb` / `mysql`.

You can also switch databases from **Settings → Database**. That flow copies your current VibeSwarm
data into an empty target database, writes the new provider and connection string to a runtime
config file (`~/.local/share/VibeSwarm/database.runtime.json`), and takes effect after restart.

To back it up, see [Updating and backups](updating.md#back-up).

## HTTPS

To also serve HTTPS, turn on **Settings → Connection → Serve over HTTPS** and restart VibeSwarm. It then generates a self-signed certificate and listens on **https://localhost:5001** as well. Your browser will show a certificate warning until you trust it (devices can install it from `/cert`):

- **Chrome/Edge**: Click "Advanced" → "Proceed to localhost"
- **Firefox**: Click "Advanced" → "Accept the Risk and Continue"

Browsers only allow installing VibeSwarm as an app and keeping the screen awake over HTTPS (or on `localhost`).

## Security

- Projects are treated as unsafe code until you mark them as your own. See [Security](security.md) for the sandbox and the malware scan.
- VibeSwarm serves plain HTTP by default. Turning on Settings → Connection → Serve over HTTPS adds HTTPS with a self-signed certificate. For production, place it behind a reverse proxy with a real certificate.
- The application calls CLI tools on the host system. Your agents authenticate through their own configurations, so VibeSwarm doesn't need their API keys.
- Credentials and environment logins are stored encrypted. API keys you add for an agent or an inference provider are stored in the database unencrypted, so keep the database and its backups private.
- All user passwords are hashed with ASP.NET Core Identity defaults.
