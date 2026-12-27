# Releasing a version

Versions follow [semantic versioning](https://semver.org): `0.1.0`, `0.1.1` for fixes, `0.2.0` for new
features, and `0.2.0-beta.1` for a pre-release. The version lives only in the release's Git tag, which
the Release workflow stamps into the build. Anything built without one reports `0.0.0-dev`, shows as
"Built from source" and is never offered an update.

## Publish

1. Optionally add a section to [CHANGELOG.md](../CHANGELOG.md), such as `## 0.2.0`. It becomes the
   release's notes. Without one, the notes list the commits since the last release.
2. Merge everything into `main`, and check its CI run passed.
3. On GitHub, open **Actions > Release > Run workflow**, enter the version, such as `0.2.0`, and run
   it. From a terminal: `gh workflow run release.yml -f version=0.2.0`.

The workflow builds and tests that commit, tags it `v0.2.0`, and publishes a release with:

- `vibeswarm-v0.2.0.tar.gz` for Linux and macOS, which the installer and the in-app updater use;
- `vibeswarm-v0.2.0.zip` for Windows;
- `SHA256SUMS`, which every download is checked against.

If a step fails, nothing is tagged or published: fix it and run the workflow again. Pushing a tag
yourself (`git tag v0.2.0 && git push origin v0.2.0`) does the same, except that the tag is already
there if the build fails.

Installs see the release within 12 hours, or as soon as someone presses **Check now**. Pre-releases
are offered only to installs that set `Updates__IncludePrereleases=true`.

To try a package without publishing it, run the workflow with the version left empty and download the
archive from the run's page.

## Keep updates safe

- **Never delete, rename or rewrite a migration that has been released.** Installs update their
  database with the ones they haven't run yet. The workflow stops if a released one is missing.
- **Don't replace a published release.** If it has a problem, publish a new version.
- **Keep the names installs depend on**: the archive prefix, the `~/.vibeswarm` folder, the
  `vibeswarm` service and the repository. They come from `AppBranding` in
  `src/VibeSwarm.Shared/Branding/AppBranding.cs`, with copies in `install.sh` and
  `.github/workflows/release.yml`, and `InstallerBrandingTests` fails when they drift. Changing them
  after the first release strands existing installs.
