# jellyfin-plugin-targeted-scan

Jellyfin plugin: handles Sonarr/Radarr/Lidarr library updates by adding or refreshing only the changed folder.
Public repo: never commit hostnames, IPs, tokens or paths from the home lab.

- Build: `dotnet build -c Release` (net9.0 = Jellyfin 10.11, net10.0 = Jellyfin 12+ and 13 dev builds).
- Tests: `dotnet test Jellyfin.Plugin.TargetedScan.Tests` (run in mcr.microsoft.com/dotnet/sdk:10.0 if the ASP.NET runtime is missing locally).
- Core logic: Core/TargetedScanner.cs; pure path rules in Core/PathTools.cs (unit tested).
- Release: push tag vX.Y.Z; the workflow builds both zips and updates docs/manifest.json.

<!-- agent-squad:start (managed by ~/repos/agent-squad/scripts/update-repos.sh) -->
## Review squad and git rules
- The global review squad applies to this repo (protocol in ~/.claude/CLAUDE.md; `/squad` to force a review).
- Do not add any Co-Authored-By, Co-authored-by, "Generated with Claude Code", Claude-Session or similar attribution to commits or PRs.
- Be token efficient: no narration of routine steps, no restating full file contents, keep summaries short.
<!-- agent-squad:end -->
