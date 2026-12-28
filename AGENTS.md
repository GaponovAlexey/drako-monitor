# Drako Monitor agent guide

## Start here

Drako Monitor is a standalone Windows x64 WPF application. Work in this repository. The monitored Linux host and the applications running on it have their own owners and release paths. Confirm the target before changing anything.

- Read [GUIDE.md](GUIDE.md) for user workflows, [README.md](README.md) for supported environments and the relevant implementation for current behavior. Keep public material in English.
- Check the repository root, branch, latest relevant changes, `git status --short` and the existing diff. Preserve unfinished work, including untracked sources and artwork. Trace the cause and callers before editing. Reuse the existing path for a feature across UI, reports and MCP.
- A request to inspect is read-only. Prefer targeted source checks. Avoid bulk screenshots, polling and repeated work. Never type into other applications on the user's desktop.
- Keep local profiles, credentials, pairing configuration, private host details, raw logs, real screenshots, histories and reports out of commits, chat and public artifacts. Never print secrets while diagnosing access.

## Code map

| Area | Start with | Preserve |
| --- | --- | --- |
| Window and tabs | `Main.cs`, `Navigation.cs`, `Pages.cs` | Stable page IDs, pinning, saved order and tray behavior |
| Appearance | `Preferences.cs`, `Appearance.cs`, `Wallpaper.cs`, `Design.cs`, `DragonArt/` | Settings migration, theme selection and responsive overlays |
| Live data | `Profile.cs`, `Feed.cs`, `collect.py`, `counters.py` | SSH lifecycle, field names, units and timestamps |
| History and charts | `History.cs`, `minute.py`, `QueryPeriods.cs`, `Charts.cs` | Coverage, gaps, counter resets and period boundaries |
| Diagnostics | `Health.cs`, `Insights.cs`, `Diagnostics.cs`, `PerformanceAudit.cs` | Evidence for advice and measured versus estimated values |
| Agent access | `MonitorMcp.cs`, `McpSettings.cs`, `McpLogs.cs` | Tool schemas, permissions, filtering and freshness |
| Load tests | `Benchmark.cs`, `bench.py`, `replay.py`, `BenchmarkReport.cs`, `ReportArchive.cs` | Cancellation, live samples, final results and saved reports |
| Terminal, journal and Docker | `Operations.cs`, `TerminalStyle.cs` | Separate interactive sessions, log filters, pause and return to list |
| Drako account | `Account.cs`, `AccountGoogle.cs`, `AccountNeighbours.cs`, `AccountHost.cs`, `AccountReleases.cs`, `Place.cs`, `AccountPanel.cs` | Optional for every feature, own sign-in window, keys only in the DPAPI file, Google answers on loopback. Neighbour apps in both directions over a pipe that is checked by path, user, process and published release files, only from the permanent place |
| Setup and networking | `Wizard.cs`, `Setup.cs`, `Security.cs`, `Vpn*.cs`, `TunnelLock.cs`, `Speed.cs` | Explicit consent, verified host identity and recovery |

## Data and server safety

- Use the connected profile and existing feed for diagnostics. Each extra SSH login can trigger alerts. Preserve strict host verification and the owner's keys. Retry transient disconnects only while connection is wanted. Respect manual disconnect, changed host keys and authentication failures. Ignore late output from old sessions.
- The embedded live collector and optional installed minute collector are separate. Only the installed collector records while the PC is off. Its target is 30 days, with potentially shorter query coverage under storage pressure. Check actual first and last samples and gaps before comparing periods. A desktop update does not upgrade the installed collector. Keep older payloads readable.
- Keep monitoring read-only. Never reset PostgreSQL statistics or change production data, settings, extensions or services to fill missing metrics. Keep expensive collection out of stress measurements, restore it on every exit path and avoid repeatedly fetching SQL text. Distinguish SQL execution time from measured CPU time and statement calls from application database round trips.
- Show missing measurements as unavailable. Never infer zero from a gap or subtract counters across a reset. Use the same period for headline cards, tables and exports. Label automatic scales separately from resource capacity. IP geolocation describes a network exit. A WARP exit cannot establish a device's location or identity.
- Server installation, firewall changes, VPN switching and container changes require explicit authorization. Preserve SSH access, existing services, post-quantum protection and a rollback path. Never weaken verification or grant extra privileges to make setup succeed.

## Local MCP and stress tests

- Codex and Claude use the same executable with `--mcp` over stdio. Keep the GUI running under the same Windows account, visible or in the tray. Pair through Settings → MCP for the selected server. Never paste the private configuration into chat or rotate keys to troubleshoot.
- Check the connected client's tool list and schema first. For a live check read `monitor_status`, then actual data such as `monitor_sessions` and `monitor_statistics`. Compare with the same server and time in the GUI. Check UTC snapshot and sample times, stale flags, permissions, pagination and coverage. Report each client's verified access and gaps separately.
- For details use `monitor_history`, `monitor_activity`, `monitor_queries`, `monitor_query`, `monitor_query_cpu`, `monitor_compare`, `monitor_db_budget`, `monitor_overhead` and `monitor_regressions`. Filtered events come from `monitor_errors`, `monitor_ssh_logins` and `monitor_docker_logs`. Keep arbitrary SQL, shell, raw logs, VPN and Docker controls outside MCP.
- Use `monitor_reports`, `monitor_report` and `monitor_timeline` for saved results before considering a new run. Preserve report history across restarts. Export to a user-chosen file only on request.
- `monitor_start` needs separate owner permission and an authorized test scope. Respect busy, load and cooldown guards. A timeout can leave a run active. Check status before any retry and use `monitor_cancel` only for the intended run. The synthetic database shares host resources. Queued actions do not measure concurrent application users.

## UI and local build

- Preserve icons, keyboard navigation, contrast and compact layouts. Use in-window overlays with immediate feedback and automatic saving. Keep expensive I/O, image decoding and connection checks off the input path. Discard outdated asynchronous results.
- Preserve Windows automatic mode, manual palettes and schedules. Store dragon visibility and card transparency independently per palette. Change the image and card background brushes separately. Keep text and charts opaque and respect high contrast. Preserve older settings formats.
- Update `languages.tsv` through the conventions in `Language.cs`. Keep all ten language columns in header order. Check long labels and narrow layouts. Keep synthetic data in `Demo.cs` aligned with UI changes.
- For an authorized build use `.\build.ps1` from the project root. It explicitly lists sources and embedded resources, including scripts and the VPN helper. Add new inputs there and check they are tracked before release. The output is `Drako Monitor.exe` in this folder. The values for Google sign-in come from the environment or from the Drako sources in `DRAKO_ROOT` and are never printed. `-Release <new folder>` also writes the four files of a release, see `CONTRIBUTING.md`. Verify the actual installed path separately.

## Releases

For every release, including previews, follow the [release checklist](CONTRIBUTING.md#release-checklist). Refresh the English GitHub description, README, user guide, packaged documentation, release notes and the entire English demo gallery together. Never publish live data or silently move a published tag. Keep the latest stable download separate from previews.

## Local updates

After every local Monitor update, always replace the installed app and restart it yourself without asking, once active tests and report saves have finished. Start it outside the agent application's process tree so that it outlives the agent. Preserve user input, SSH settings, keys and permissions. Restore the connection and previous tab. Verify the new process and check the changed feature against live data before reporting success. Avoid taking input focus or driving other applications.

1. Apply this procedure when replacing the installed executable. Documentation edits alone require no restart. Identify the GUI by executable path and arguments, including a hidden tray instance. Leave separate `--mcp` clients, VPN services and unrelated processes running.
2. Record the active page ID, window or tray state and connection intent. Check for unsaved work and active terminal operations. Where MCP is available verify `state=idle` and `reportSavePending=false`. Keep the previous executable available for rollback. Close the GUI gracefully. Preserve the profile and archive under `%LOCALAPPDATA%\DrakoMonitor`.
3. For a previously connected session use `--resume-monitor <pageId>` or `--resume-tray <pageId>` as appropriate. Both request reconnection. `--account` opens the account window. Respect a deliberately disconnected session. Reserve `--startup` for login startup.
4. If the program runs from its permanent place (`Place.Home`), replace that file. A build whose release files are not published yet opens no door there and makes neighbour apps ask before they sign in, so publish the files first.
5. Verify the running path, process and file version. For a connected server confirm a fresh `sampleUtc`, `connected=true` and `stale=false`. Check the changed behavior and any affected MCP reads. Distinguish source review, build, local installation, runtime verification and public release in the handoff.
