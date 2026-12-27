# Troubleshooting

## Certificate warning

Expected with self-signed certificates, which VibeSwarm only uses while Settings → Connection → Serve over HTTPS is on. Turn it off and restart to serve HTTP only, accept the warning in your browser, or put a real certificate in front with a reverse proxy.

## Port already in use

```bash
# Windows
netstat -ano | findstr :5000

# Linux/macOS
lsof -i :5000
```

Change the port in `.env` via `ASPNETCORE_URLS`.

## Agent not detected

- Verify the CLI tool is on your PATH: `claude --version`, `opencode --version`, `copilot --version`
- Check the application logs for detection results, including how each CLI's version compares
  to the release VibeSwarm was verified against.
- You can always add agents manually through the web UI under Providers.
