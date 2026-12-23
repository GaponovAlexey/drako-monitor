# Drako Monitor user guide

[Dashboard gallery](README.md) · [Connect your first server](#connect-your-first-server) · [Automatic setup](#automatic-setup)

## PostgreSQL load test

Open **Stress test** after **Reliability** (Ctrl+B), review the impact and choose **Start test**. Prefer a quiet staging host. This manual action starts a temporary PostgreSQL instance on the SSH host, with its own private Unix socket, synthetic data and no TCP listener. It shares CPU and storage with other services. It never copies production rows or runs benchmark statements against your monitored database. Requires a non-root SSH account, matching PostgreSQL 14+ server tools and pgbench in /usr/lib/postgresql/<major>/bin, 1 GiB free in /tmp and 768 MiB available memory. Cancel stops the workload and keeps completed stages onscreen. Results are scoped to the current connection.

Choose a workload on 100,000 synthetic tasks. Target percentages for list reads, substring searches and transactional edits with history are Mixed 60/25/15, Read 90/5/5, Search 15/80/5 and Write 30/10/60. The stress test tab previews current host metrics and runs four equal stages of 1, 4, 8 and 16 clients. Choose 12 seconds (default), 20 seconds, 40 seconds, 1 minute or 2 minutes of sustained load. Setup, the final burst and cleanup take additional time. The top gauges track current server usage and mark the peak seen during the run. Hover over a chart to inspect its timestamp. During a run the tab samples host CPU, RAM, network and disk plus test throughput and P95 latency at approximately 0.1-second intervals. Switching tabs leaves the run active. Return to the test tab to view or cancel the run. These samples stay in memory for the current connection. The summary counts four completed stages and one fully processed burst. Completion does not certify a latency target. It flags throughput gains below 10%, average CPU at least 90% or I/O wait at least 10% over five or more active samples at 16 connections, and peak RAM use at least 90%. The highest measured throughput is not a proven capacity limit. SQL/s counts data statements, excluding transaction control. The final burst models 100, 500, 1,000, 2,000, 3,000, 5,000 or 10,000 queued actions. Equal queues use four connections for 100 and 500, eight for the other sizes. This is a count of actions, not database connections. The last five completed bursts are compared during the current SSH session. Burst results include waiting from the first start until each completion. The charts retain only sustained stages, excluding startup, teardown and the burst. The action-time chart excludes queueing. The elapsed clock includes preparation and cleanup. After completion the top gauges show mean CPU use, memory use and disk active time during active samples at 16 connections. The tick indicates the stage peak. Disk active time does not measure bandwidth capacity. P95 is the 95th percentile. These short measurements omit application, network, login and connection setup costs. They cannot predict a maximum live user count.

**Report** appears beside Biskvit after the run. Copy the report or save the same UTF-8 TXT file before starting another test or reconnecting. Stopped runs with samples can also be exported. The tab-separated sections include per-operation timings, stage summaries, queue latency, the full host timeline and a separate cumulative snapshot of up to 5,000 monitored database queries ranked by execution time. Query IDs help match entries in the Queries tab. The statistics can predate the test and cannot establish which query caused a CPU spike. Review the file before sharing. It includes operational metrics and query IDs, and excludes SQL text, object names, server addresses and credentials.

## Local MCP for desktop agents

Open Settings → MCP on the desired server and enable access to metrics and reports. Copy the private configuration into your local MCP client. It launches this same executable with --mcp over standard input/output. Keep the main app open or in the tray under the same Windows account. No HTTP listener or cloud relay is started. Your AI client may forward tool results to its provider. Keep pairing data out of chats and repositories.

- monitor_status returns the latest sample, permissions and test progress. monitor_reports lists the last 20 reports captured with access enabled in this profile session. monitor_report reads one by run ID in pages using the returned nextOffset. Switching profiles or exiting clears the list.
- With separate permission, monitor_start runs a real PostgreSQL workload on the selected server. Choose mixed, read, search or write, 100/500/1000/2000/3000/5000/10000 queued actions and 12/20/40/60/120 seconds. One test at a time, with five minutes between agent starts in the running app. No confirmation from Monitor. Client approval settings still apply.
- monitor_cancel stops an agent test by run ID. Turning off test permission also stops an active agent test. Turning off access clears the shared list and revokes the pairing for all clients using it. Re-enable and copy the new configuration to pair again. Access is off by default. No shell, SQL execution or arbitrary file tools are provided.

### Read-only diagnostics

All five tools reuse the selected session. Times are UTC. Pass periodMinutes (5, 60 or 1440) and optionally endUtc (ISO 8601 Z). Follow nextOffset as offset, keeping endUtc fixed. Pages contain up to 20 items.

- monitor_queries sorts by totalMs, meanMs or calls. Uses complete server intervals when available, otherwise current session counters. Check source, observedSeconds, loading and partial. Missing baselines, resets and newly observed IDs can leave partial coverage. Share is over observed changes. maxMs is null when a cumulative maximum cannot establish the interval peak. Monitor tags are best effort because PostgreSQL can group clients together.
- monitor_query takes queryId as a signed decimal string. sqlShape retains approved SQL keywords and punctuation only. Page it separately with textOffset and nextTextOffset. Only intervals with measured calls are included.
- monitor_history accepts stepSeconds (10–3600). Empty buckets are omitted. Values are sample means, with separate peaks. During a test only host metrics are collected. CPU uses a trailing window of up to about half a second.
- monitor_activity returns the last database sample, including active sessions, open transactions and blocker PIDs. Check stale and snapshotUtc.
- monitor_compare accepts beforeEndUtc and afterEndUtc for equal windows, or beforeRunId and afterRunId for two reports in this session. Period comparisons include paginated query deltas. Optionally filter by queryId. Pin both period ends when paging. Check beforeObservedSeconds and afterObservedSeconds before comparing totals. Change percentages are null for zero baselines.

## Track disk space

**Tables** refreshes every two minutes. Search by schema or name and sort before paging. Hover over a column heading for an explanation. The summary and suggested checks cover the full filtered result, not just one page. They compare consecutive samples during this connection. Monitor highlights tables with at least 10,000 live rows and 10 new sequential scans, or at least 1,000 old row versions and a 10% share. These are review hints only. Monitor never changes indexes, runs vacuum or deletes tables. The list includes up to 3,000 user tables by relation ID. Totals cover the database. Activity counts sequential and index scans, not SQL statements. Writes count inserted, updated and deleted rows. The interval column needs two samples. PostgreSQL 16+ supplies last scan times. Earlier versions show when this connection detected a counter increase. Missing observations are unknown. Zero counters after a reset are not grounds for deleting a table.

**Tables → Disk space → Growth** compares the first and last available table snapshots in the selected range. Click the heading to sort in either direction. The dates show actual coverage. Growth includes indexes and auxiliary storage. A dash means no comparable sample. The summary uses all matched tables, regardless of search. Other differences include system data, newly created or removed tables, unlisted relations and differences in sample timing.

Table history starts with version 1.51. While connected, the desktop saves numeric database and relation IDs and byte counts about every two minutes. Daily files start with a full snapshot and store changes between readings. They add storage proportional to table activity. Clearing local history removes these snapshots. The optional offline collector retains database totals only. No per-table changes can be reconstructed before the first snapshot.

The database chart uses the system disk as a size reference when possible. The percentage compares database bytes to system disk capacity. The space available on that disk is shared with other files. Check storage placement separately for external tablespaces, quotas and dedicated volumes. Switch to **Auto scale** to magnify small changes.

**Overview** and **Server** chart used space separately from disk read and write speeds. **Server** also charts database size when PostgreSQL metrics are available. Wide windows show three columns.

Hover over a chart to inspect a sample in local time. The disk chart shows used and available space, the percentage used and the change since the previous sample. The amber diamond marks the largest absolute change between consecutive samples in view. The disk scale defaults to zero through the largest capacity recorded in view. The button at the top right of each chart shows the current scale. Click it to switch between From zero and Auto scale for a closer look at changes. Percentage plots use 0–100% and connections use the configured limit when available. Metrics with no known capacity use zero and the observed peak with headroom. These settings are saved locally. Available space excludes system reserves. Gaps stay blank. No change is calculated across a disconnect.

On Overview, select a disk sample to compare it with its predecessor. **What changed?** starts at the largest change. The summary highlights the largest change in the same direction if the measured totals explain at least half the movement. It shows the signed residual and any missing samples. Concurrent changes are estimates and cannot identify a specific process. The collector measures PostgreSQL database size and local storage under /var/log, /var/cache, /var/backups and /var/lib/pgbackrest. The last two are combined. Temporary folders (/tmp and /var/tmp) and system packages (APT lists and Snap archives) are measured separately. No filenames are stored. Only directory totals on the root filesystem are reported. Missing permissions, timeouts and older history can leave gaps. Remote backup storage is excluded. Overview also shows live Docker image size and build cache from docker system df every two minutes. These totals can share layers. For increases of at least 32 MiB, Monitor checks for a nearby local Docker image creation (10 seconds before to 90 seconds after the sample). It stores only event times and treats timing as a clue, not proof. Overview also shows recognized operations for the selected period. Monitor looks back up to 24 hours on connection, then reads recent journal entries every 30 seconds. It keeps up to 4,096 timestamp and category pairs per profile. Only recognized sudo, Docker and systemd entries are included. Commands, paths and identities are never sent for this feature. A matching operation in the sample interval is a possible cause only. A logged command may fail and other processes may change the same disk. Clear history removes local events, but reconnecting can retrieve recent journal entries again. The next 22 seconds of continuous samples show whether disk usage kept rising or fell back.

Use the VPN menu in the header to see the selected server and mode, open VPN settings or connect and disconnect Drako VPN independently of SSH. The monitor does not control Cloudflare WARP. Turning off managed Drako VPN also disables its automatic startup.

## VPN

![VPN server selection](screenshots/vpn.png)

VPN is optional and independent of SSH monitoring. The VPN tab controls [OpenVPN Community for Windows](https://openvpn.net/community-downloads/) through OpenVPN GUI. Install the x64 version with the interactive service, GUI and OpenVPN Data Channel Offload driver. A single TAP-Windows6 adapter is supported on PCs without DCO. Before upgrading an existing automatic TAP connection, disable automatic VPN and reconnect with the new version. Use default per-user configuration and log directories. Tested with OpenVPN 2.7.10 and OpenSSL 3.6.5. Leave WARP and other full-tunnel VPNs disconnected.

### Choose a mode

Open **VPN → Mode**, select a server and connect. Choose **Change** or click the active mode to switch on the same server. You can select another mode while reconnecting. The last selection wins. The app blocks direct host traffic before disconnecting, checks the new tunnel and its routes, then applies the destination policy. Full traffic modes also check the exit IP. Split modes intentionally allow other traffic after the transition. Switching interrupts existing sessions and temporarily blocks Windows IP forwarding. If the new tunnel fails, the app tries to restore the old one. If both fail, the lock stays on. **Restore direct internet** explicitly removes it and disables automatic VPN. Disconnect first to change servers. A fresh launch defaults to **Traffic and DNS (HTTPS)** unless a profile is already connected. Connecting updates the routing directives in your local profile. Only an exact match to a bundled policy is accepted.

| Mode | Internet traffic | DNS |
| --- | --- | --- |
| Traffic and DNS (HTTPS) | VPN | Gateway → Cloudflare over HTTPS |
| Traffic and DNS (TLS) | VPN | Gateway → Cloudflare over TLS |
| Traffic and DNS (UDP) | VPN | UDP to Cloudflare, unencrypted after leaving the gateway |
| DNS only (HTTPS / TLS) | Direct | Only system DNS uses the VPN and the selected encrypted upstream |
| Local proxy | Only apps configured for SOCKS5 at 127.0.0.1:1080 | Use socks5h for remote resolution over TLS |
| Traffic only | VPN | Existing system DNS settings remain in place |

The DCO badge confirms the Windows offload adapter and OpenVPN log entry. Server offload is independent. The portable server installer uses the standard userspace data channel. For Linux DCO, use a compatible kernel module and DCO-enabled build. Verify the live tunnel type and retain the TLS, certificate and data cipher requirements. Every mode uses the same hybrid VPN. Windows sends ordinary DNS packets **inside the tunnel** to the gateway in HTTPS and TLS modes. The gateway can read them. It requires TLS 1.3 and X25519MLKEM768 to Cloudflare, with standard Web PKI authentication and no plaintext retry. The gateway never inspects your HTTPS content. Traffic outside the chosen scope, including apps with their own DNS settings, has no such guarantee. The local proxy accepts IPv4 TCP connections from local processes while the monitor runs. Closing to tray keeps it available. Fully exiting stops the local listener.

**Block dangerous sites** is on by default for new DNS connections. This setting uses Cloudflare Security DNS for known malware and phishing domains. It does not filter web content or override apps with their own resolvers. Toggle it in Settings or VPN. Changes reconnect the tunnel. Existing connections keep their active policy until changed. DNS filtering requires gateway v4 for HTTPS and TLS. Older gateways should be upgraded first. In UDP mode the filtered resolver is 1.1.1.2 with 1.0.0.2 as backup. Traffic-only and local proxy modes do not control system DNS.

**Network** shows five minutes of receive and transmit rates on the PC’s active IPv4 interface. The chart uses monitor samples and transfer events. It measures current usage. **Speed test** uses eight parallel Cloudflare streams for 15 seconds down and 15 seconds up. **Stress test** uses twelve streams and 30 seconds per direction. Traffic scales with connection speed and can reach several gigabytes. Average throughput counts application payload read or written during each timed window. Upload includes bytes written to the local network stack and requires a successful response. The headline rate excludes the first two seconds of each phase. The full average includes startup. Peak uses a rolling window of at least three seconds. Results identify the adapter used during the measurement. Ping measures ICMP to 1.1.1.1 before and during each phase. Both start only when clicked and can be cancelled. Results include connection overhead and depend on the current route. Split modes may use the direct connection.

Encrypted DNS and proxy modes need the updated gateway. The original 1.12 gateway only supports UDP and traffic-only routing. To upgrade, keep the original container and PKI, stop it, disable its restart policy and rename it, then use the two files below with a new device name. Existing client credentials remain valid. To roll back, stop and rename the new container and restore the original name and restart policy before starting it.

### Automatic VPN and network lock

On Windows x64, **Start with Windows and reconnect** installs a private profile in OpenVPN Service's config-auto folder. It starts at boot, even before opening the monitor. OpenVPN detects a dead peer and retries with a backoff. The supplied server sets a 60-second inactivity timeout. The monitor's tray preference controls SSH and the local proxy listener separately. For a single GUI session instead, clear the startup option.

For full traffic modes, **Block internet on VPN loss** installs persistent Windows Filtering Platform rules. They restrict Windows host traffic to the selected VPN adapter, loopback, DHCPv4 and UDP 1194 to the selected endpoint. The rules also restrict local network access. Other users of this PC are affected. Virtual machines, forwarded traffic and pre-filter boot traffic are outside this guarantee. DNS-only and proxy modes intentionally leave other traffic online. Protection ratings describe routing and DNS coverage, independent of the network lock.

For automatic VPN, turn on **Settings → Switch VPN modes without repeated prompts**. Approve the Windows service installation once. Any process running under your Windows account can then select one of the seven modes on this server, including modes that allow direct traffic. The service accepts no commands, paths or keys. Turn off the setting to uninstall it. Service changes and manual VPN sessions still require administrator approval.

Use a dedicated OpenVPN installation with the automatic OpenVPNService, one adapter for the chosen driver and no other auto profiles. Windows requests administrator approval to enable or disable this mode. The first locked connection checks the public IPv4 via Cloudflare using Windows curl and expects the configured exit IP. A failed check rolls back the new rules. **Disable automatic VPN** removes the lock and the service profile, restoring ordinary network access. Do this before deleting the application, changing VPN adapters or removing OpenVPN. Offline recovery from an administrator terminal in the application folder:

```powershell
& ".\Drako Monitor.exe" --vpn-service off
```

The VPN endpoint normally has a direct route that the lock blocks for web traffic. For a co-hosted HTTPS site only, you can set VPN_HTTPS_ORIGIN to its exact DNS name when installing gateway version 3. The gateway maps a matching single IPv4 answer for its own public IP to the tunnel's gateway address, which forwards only HTTPS to the original host. This option requires gateway DNS (HTTPS or TLS). Clients using their own resolver may still be unable to reach the co-hosted site.

### Bring your own Linux server

1. Use a trusted Linux host with a public IPv4 on its interface, Docker Engine, iproute2, /dev/net/tun and inbound UDP 1194. Check that both 10.86.42.0/24 and 10.86.43.0/24 are unused. Reserve /opt/drako-vpn and the drako-vpn Docker name for this deployment. Review vpn-server.sh before running it as root.
2. Copy vpn-server.sh and vpn-gateway.go to the same folder on the server and run `sudo sh vpn-server.sh 203.0.113.77 laptop`. Replace the example IP with the actual server IP. Docker publishes UDP 1194 to that address and may bypass host firewall frontends. The container has NET_ADMIN in its own network namespace, a two-CPU limit and 192 MiB of memory. It routes IPv4 and blocks common private network destinations. Prefer a dedicated host without other sensitive services. New gateways request 4 MiB socket buffers, a 4096-packet TUN queue, fast I/O and a 1450-byte MSS adjustment target including tunnel overhead. Linux may cap the buffers at net.core.rmem_max and net.core.wmem_max. The installer leaves host limits and existing server profiles unchanged. Tune for your own route and verify latency under load.
3. Transfer /opt/drako-vpn/laptop.ovpn privately over authenticated SSH. The file contains the device private key. Keep it out of cloud folders, chats and Git. Remove the transfer copy from the server once verified. Use a unique name for each device. Re-run the script with a new name to issue another device certificate. Protect the server CA key. Certificates last 365 days. Plan renewal of both server and client certificates before expiration. The script does not automate revocation or renewal.
4. Choose VPN → Add server. Import the file and select its server. Use a descriptive filename such as Canada.ovpn. Repeat with a different server to add more destinations. Only the strict profile format generated by the matching release is supported. The app copies credentials to %USERPROFILE%/OpenVPN/config under DrakoPQ-*.ovpn. Keep this directory private. Disconnect before changing servers. To retire a profile, disconnect it, exit the monitor and remove its local copy securely. Removing a local file does not revoke credentials.
5. Choose Connect VPN. Confirm the address of your exit independently. A connected indicator requires a matching OpenVPN log, an active TAP adapter and IPv4 route checks. On errors check the OpenVPN GUI log. The VPN stays active when the monitor closes. The automatic VPN uses its own Windows service log.

The supplied profiles require TLS 1.3 and X25519MLKEM768 hybrid key exchange with ML-DSA-65 certificates and AES-256-GCM data encryption. No classical-only group is offered. Full traffic modes block IPv6 internet traffic. Split modes leave normal IPv6 routing intact. Without network lock, a dropout or a more specific route may expose the ordinary connection. The server operator can observe traffic metadata. This is a personal VPN, not an anonymity service.

## Automatic setup

Choose **Set up SSH**, enter **user@host** and select a private key or ssh-agent. Choose **Automatic setup**. For a new host, first check the OpenSSH fingerprint through a trusted channel. Review the detected features and confirm once. Cancel before confirmation to leave the server packages untouched. The review expires after five minutes. The monitor opens a fresh SSH connection for collection.

On Debian and Ubuntu with Bash and root or existing passwordless sudo, the wizard can refresh APT indexes and install listed dependencies from configured repositories. These include Python 3, geoip2, networking tools and the PostgreSQL client when a local socket is detected. If no supported database exists, it downloads [DB-IP City Lite](https://db-ip.com/db/download/ip-to-city-lite) over HTTPS, validates the database and stores it on the server. No private key is uploaded. Review the separate sudo option for ongoing collection. A failed install can leave packages installed. Run setup again to check what remains.

With limited access, other distributions or --first-run, setup only checks capabilities. Use an existing Python 3.8+ environment or ask the server administrator to prepare dependencies. Choose a database manually when several are available. The network options below are off by default. Review the server and ports before confirming. Setup does not create database roles or change sudo policy.

- **Enable UFW** is intended for a fresh systemd host with a standard inactive UFW configuration, ss and no unrecognized public listeners. The wizard allows the actual SSH port and detected HTTP/HTTPS ports, adds UDP 1194 if VPN is selected, and enables low logging. It schedules UFW disablement in 100 seconds before activation, then checks a fresh SSH connection to cancel the timer. This safeguard does not restore saved rules. Existing active firewalls are left alone. Check provider rules separately and keep console access available.
- **Set up VPN** requires a dedicated server with a public IPv4 assigned directly to the SSH endpoint, systemd, TUN, ss, free UDP 1194 and no existing Drako gateway. Disconnect other VPNs first. The wizard may install Docker from APT and start it. Docker can change forwarding and expose UDP 1194 independently of UFW. On Windows, WinGet can install OpenVPN Community if missing. Windows may ask for elevation. The wizard validates the generated profile over SSH and imports it locally. Open **VPN** to connect when ready. No tunnel is switched automatically.
- Setup can finish partially. Check the server before retrying. An existing gateway is never replaced. Use the manual steps below for another device. See **VPN** for network requirements and limitations.

### Optional history while the PC is off

Choose **Automatic setup → Keep history on the server** and confirm. For an existing active profile, disconnect SSH first, then open **Settings → Edit**. On Ubuntu or Debian with systemd, Python 3.8+ and root or passwordless sudo, this installs a one-shot service and a timer. The option is off by default. No extra port, web API, SSH key copy or database password is required. Check the latest sample in **Reliability**. The first sample has no rates.

One collector per host writes one numeric sample per minute to /var/lib/drako-minute/history.sqlite. It retains 30 days of CPU, memory, root filesystem, network and disk counters. Specify a local database, role and port before setup for PostgreSQL samples (local postgres account and existing socket authentication required). A missing database reading does not stop host history. Match these same settings on each PC. The collector never stores SQL text, process names, IP addresses, SSH events or HTTP paths. Security events, service details and per-verb statistics stay live-only. The optional Nginx log below adds request rates, HTTP error counts and API timing to server history.

On SSH connection, days arrive newest first, one per live sample. Leave the app connected for up to 31 samples to import a full month. Local readings within 30 seconds take precedence. Clearing local history does not clear the server, so reconnecting can import it again. The desktop samples every 10 seconds while connected. No data can be collected during a host outage. To stop server sampling without deleting the records, run `sudo systemctl disable --now drako-minute.timer`. Use `sudo systemctl enable --now drako-minute.timer` to resume.

### Reading the insights

Select a chart point for the nearby metrics. Overview scores the selected server from 100 down to zero. Each finding shows its deduction and a suggested check. Missing CPU, memory or disk utilization hides the score. Optional metrics only contribute when available. A busy process is a lead, not proof of cause. Process CPU is per core.

CPU, memory, disk wait, database connection usage and API latency use the median of at least 20 sampled minutes in the preceding hour, excluding the latest five minutes. Unusual increases must clear both a minimum threshold and five median absolute deviations. Fixed limits work during warm-up. The active window shows issues immediately. Background Windows alerts require three consecutive live samples and are limited to once per hour per profile and issue during a session.

Disk estimates use up to 24 hours of history, at least 12 populated half-hour buckets spanning six hours, and the median growth rate between buckets at least three hours apart. The estimate assumes that growth continues. A flat or falling trend has no exhaustion date.

Overview separates 24-hour server events from disk operations for the selected range. Each list has its own page controls. Select a timestamp to inspect a nearby sample when available.

Overview lists up to 25 recent SSH logins separately from other events. Expand a count to see earlier times. Grouping requires a matching key identity, account, address, method and monitor status. Only sessions matched to this monitor are labeled as metrics collection. SSH login records alone cannot establish intent.

Other servers added with **Watch** have independent SSH sessions and numeric history. Watches last until removed, disconnected or the app exits.

**Reliability** compares local hourly averages using available samples, including partial days. Empty hours are unknown. APT uses the local package lists. TLS shows the earliest expiry of local Let's Encrypt full chains. Remembered ports are a comparison baseline for listeners, not a public reachability test. The schematic map uses approximate exit locations from the server's local GeoIP database. Backup information uses pgBackRest with a matching stanza. The reported database size is before compression. Repository status and WAL statistics cannot verify a restore.

In **Security**, the latest 25 SSH sign-ins are grouped by account, key identity, IP and method. Click a row with a count to expand that group. The latest sign-in stays at the top and earlier entries appear below it. Unknown key identities stay separate. The grouping token lasts for one SSH session and is never written to history.

### Advanced Nginx monitoring

Select **Automatic setup → Advanced Nginx monitoring**. Add **Keep history on the server** for offline samples. Both options are opt-in. This requires a running system Nginx on Ubuntu or Debian with systemd, Python 3.8+, logrotate and root or passwordless sudo. The wizard does not install a web server. It skips unsupported configurations and detects an existing Drako log. Review your settings before confirming.

The wizard backs up affected files under /root/drako-nginx-* and adds a second log alongside supported access logs. Original destinations and disabled logging stay unchanged. It creates a dedicated metrics group, a collector service drop-in and a daily log rotation rule. A known 1.43 collector, if present, gets a compatible log reader. The wizard checks Nginx syntax, requests a graceful reload and checks the workers and open file. On failure it attempts rollback. If recovery is incomplete, check the running service and the private backup before retrying. Other wizard components have separate install steps.

The extra log stores only status, duration, an /api/ flag and an allow-listed HTTP verb. The original logs keep their own privacy settings. The reader limits each interval to 2 MiB. Containers, nonstandard paths, conditional log rules and ambiguous configurations may need manual setup. Without this option, live timings require the regular access log to end with rt=$request_time or request_time=$request_time.

On **Server**, the Nginx charts show requests per second and average and maximum API time. Select a point for the count of API requests taking at least one second. Upgrades (HTTP 101) count towards request traffic but are excluded from API timings and slow counts. Counts cover the sampling interval (10 seconds live or one minute from the server). A dash means no measurement.

**Tables** lists up to twelve large indexes with zero reported scans, excluding unique, primary, exclusion, replica identity and constraint indexes. Check observation time, resets and infrequent workloads before making changes.

## Connect your first server

1. Use Windows 10 or 11 x64 with .NET Framework 4.8 and the OpenSSH client. The Linux server needs Bash, Python 3.8 or newer, procfs and sysfs. Use an account with only the permissions you need.
2. Choose **Set up SSH**. Paste `monitor@server.example` or enter the host and SSH username separately. Adjust the port under **Port, name and WSL** if needed.
3. Choose an OpenSSH **private key** on your PC. Do not select the .pub file or the SSH configuration file. For an encrypted key, unlock it with ssh-agent first. You can also select **Use ssh-agent or default keys**.
4. For an unfamiliar server, expand **First connection verification** and choose **Verify host key**. Compare the fingerprint with the owner through a trusted channel. Stop if it differs. Verification opens a separate short session.
5. Choose **Connect via SSH**. Rates appear after the second sample. **Disconnect** ends the session. Network failures trigger retries after 10, 20, 40, 80 and 160 seconds, then every five minutes. Disconnect cancels retries. Check your settings manually after an authentication or host key error.

Enable **Connect in the tray at Windows sign-in** in Settings to launch the current executable and connect to the last selected saved profile when you sign into Windows. This per-user option is off by default. Keep the executable in a stable location. Turn it off before moving the file. SSH must work without interactive prompts.

For PostgreSQL, install psql on the remote host. Configure a local database role that can read the statistics you need. When more than one database is found, select one under **PostgreSQL and backups**. Query IDs require pg_stat_statements.

## Explore the dashboard

| Server resources | PostgreSQL |
| --- | --- |
| [![CPU, memory, disk and network](screenshots/server.png)](screenshots/server.png) | [![Database activity and cache](screenshots/postgresql.png)](screenshots/postgresql.png) |
| **Tables** · size, index use and vacuum | **Queries** · total and average execution time |
| [![Table sizes](screenshots/tables.png)](screenshots/tables.png) | [![Query identifiers and time](screenshots/queries.png)](screenshots/queries.png) |
| **Services** · systemd, Nginx and Docker | **Security** · SSH logins and traffic spikes |
| [![Service and container status](screenshots/services.png)](screenshots/services.png) | [![SSH authentication summary](screenshots/security.png)](screenshots/security.png) |

Select 5 or 15 minutes, 1, 6 or 24 hours, 7 days, 30 days or **All**. All uses the complete local history for this connection. Longer ranges retain peaks and gaps while reducing the number of displayed points. Raw files stay intact. Use **Earlier** to browse saved days and **Current metrics** to return. Tables, Queries and Services always show the live connection. Opening them exits the archive. Scroll with a wheel, touchpad, touch or keyboard. High contrast mode keeps the system scrollbar.

## Settings and keyboard shortcuts

Open the gear at the top right. Choose **Add connection** to save a second Linux server without ending your current session. Choose **Switch** on the saved server to close the current SSH session and connect to the new server. Use **Watch** for additional live server summaries. Each target keeps its own history. Use **Edit** on an inactive profile to update its settings.

| Shortcut | Action |
| --- | --- |
| Ctrl + , | Open settings |
| Ctrl + N | Add a connection |
| Ctrl + L | Choose a language |
| Ctrl + 1 to 9 | Switch tabs |
| Ctrl + 0 | Return to current metrics |
| Ctrl + T | Toggle always on top |
| Esc | Close the current dialog |


## Appearance

By default, Monitor follows the Windows app color mode. Open Settings and select Theme to preview eight palettes. Select a fixed theme, follow the Windows app color mode with a separate palette for each mode, or schedule two palettes by local start time (24-hour format). The schedule works across midnight. Themes, modes and valid times are saved immediately. Escape or a click outside closes the picker. The soft diagonal transition respects the Windows animation setting. Preferences stay on this PC.

## Language

Open **Settings → Language** to switch without ending SSH. The initial language follows Windows, with English as the fallback. Available languages are English, Russian, Ukrainian, Polish, Spanish, German, French, Portuguese, Italian and Simplified Chinese. Some translations are machine-assisted. Corrections are welcome in `languages.tsv`.

## Move to another PC

Under **Move to another PC**, select **Save profile**. On the new PC, choose **Open profile** and review the host, files and sudo setting. A .drakomonitor file contains plain-text connection metadata. Keep it private. It contains no private key material or history. For a Windows key, provide the key separately next to the profile or choose its local path. For WSL, provision the SSH client and matching files in the Linux user's .ssh directory first. Only load trusted profiles.

## Permissions and privacy

The SSH account runs the embedded Python collector. Background sampling is installed only when selected. Do not enable sudo unless you trust the server and have reviewed its permissions.


- Linux CPU, memory, disk usage and throughput, default-route interface, process groups and network traffic. Restricted procfs, overlay filesystems, containers, alternative network configurations and missing utilities can limit the available data.
- PostgreSQL 14+ uses local psql, read-only transactions and short statement timeouts. Configure a local role and port when required. If discovery finds multiple user databases, select one by name. No database passwords are requested or copied. Some columns require statistics permissions. Query identifiers require pg_stat_statements. Numbers include monitoring activity.
- Docker stats use local Docker CLI and systemd cgroup v2 paths. Without the dedicated wizard log, Nginx monitoring uses the default access log path, standard quoted request format and aggregates only new entries. Systemd services and timers are optional.
- **Firewall** refreshes every 30 seconds. It shows UFW status, numeric inbound ALLOW rules (summarized without source or interface restrictions), and non-loopback listeners from ss. These do not prove external reachability. Docker can publish ports outside UFW. The Ubuntu tools and journal access are optional. No rules are changed.
- **Blocked by UFW** uses the latest 5,000 inbound UFW BLOCK kernel messages from the last 24 hours. Logging limits and retention may reduce the totals. TCP attempts group initial SYN packets by source and destination addresses and ports within 60 seconds. UDP and total counters count packets, not sessions. Select the card to see source IPs, estimated countries, destination ports, protocols, TCP attempts, packet counts and last activity. Rows are grouped by source IP, destination port and protocol, with the most packets first. Select a column heading to sort or reverse the order. Search for a country or port and protocol to filter all pages. Each picker ranks its options by packet count with the other filter applied. The leading country and leading port are calculated independently. Addresses travel over the existing SSH session and are not written to local history. Country lookups use only the optional local GeoIP database on the server. Missing measurements are not reported as zero.
- The security tab reads the last 24 hours of available OpenSSH journal entries, limited to 5,000 records. Accepted authentication and explicit authentication failures are counted. This cannot identify people behind shared SSH accounts. It does not count every port connection as an SSH attempt. The last 25 rows show local time, user, device, source IP, network region and method.
- **Device** matches this monitor's own SSH connection using its source address, source port, account and start time. Only the last 25 matching journal timestamps (microseconds) are remembered per profile. Reset history clears them. A dash means unknown. A shared key, a VPN exit or an address alone cannot identify a computer.
- To label other sessions, use a separate SSH key for each device. In a root-managed, readable `/etc/drako-monitor/ssh-devices.tsv`, put the OpenSSH SHA256 fingerprint, a tab and a display name on each line. Only the name is sent to the dashboard. It identifies the key used, so keep private keys on their assigned machines. Labels grant no access.
- **Network region** estimates the network exit. The collector uses Python geoip2 on the server with GeoLite2-City.mmdb, dbip-city-lite.mmdb or GeoLite2-Country.mmdb in /usr/share/GeoIP, in that order. No addresses are sent to a lookup service. Missing data leaves a dash. Optional [IP Geolocation by DB-IP](https://db-ip.com/) uses [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). No database is bundled.
- Optional Cloudflare exits use the [official geofeed](https://api.cloudflare.com/local-ip-ranges.csv) ahead of generic geolocation. Download that CSV and run `sudo python3 cloudflare-feed.py local-ip-ranges.csv` on the server. Repeat to refresh the snapshot. The monitor performs local lookups only. The exit region describes the IP allocation, not the device location or the nearest Cloudflare node.
- After verifying WARP on the client and matching its exit address with the SSH log, add its SHA256 key fingerprint, a tab and the exact exit IP to root-managed, readable `/etc/drako-monitor/warp.tsv`. This labels matching Cloudflare sessions as WARP. Remove stale entries after changes.
- For a device that changes exits, put its unique OpenSSH SHA256 fingerprint on a separate line in `/etc/drako-monitor/warp-roaming.tsv`. Other IPs in the offline Cloudflare feed then show **≈ Cloudflare WARP** for that key. This is an inference, not live proof. Neither file grants access or changes notification settings.
- Optional private labels can be supplied in login-labels.tsv beside the profile's daily history files. Use UTF-8 and one tab between an exact IP and its region, or between an exact event (Unix seconds, SSH user and IP separated by spaces) and its device label. Example keys are `192.0.2.19` and `1780927200 ops 192.0.2.19`. The app never writes this file. These labels are local display hints, independent of SSH trust. Remove it manually to erase your notes. Do not publish it.
- Website bursts are observed runs of at least 100 HTTP requests per second on average over a sample. They are not proof of an attack. The optional OVHcloud Canada report uses a separate manual request to the [VAC events API](https://developers.ca.ovhcloud.com/reference/security/anti-ddos/observability/). Enter your own public IPv4 and a short-lived read-only bearer token in the local dialog. The token is used in memory for that request. No cloud credentials are bundled. The report is a snapshot for the selected IP, not continuous coverage. Counts are detections, not attribution. [Provider coverage](https://docs.ovhcloud.com/en/guides/bare-metal-cloud/dedicated-servers/network-security-dashboard).

## Local data

Close the window with **X** to keep collecting samples in the Windows notification area. Click the tray icon to restore the dashboard. Right-click it and choose **Exit** to disconnect and quit, or press **Ctrl+Q** in the main window. Live collection requires an active session and an awake PC. The optional server collector continues recording minute samples while the PC is off. Demo windows close normally.

Opening the app again brings your existing window or settings dialog to the front, including when minimized. The selected tab and SSH session stay open. Demo mode has its own window.

The most recently selected connection is shown on startup. Existing single-server settings are imported when you save a connection. Launch with --first-run to practice entering connection details without overwriting saved settings. This uses a separate history folder. Settings include the key path and optional WSL profile, never the key file. Settings and numerical history are stored under the current Windows user's LocalAppData/DrakoMonitor, outside the release. Daily history files use UTC. Chart times use the PC clock. Each target gets a separate history derived from its host, SSH account, port, database selection and WSL configuration. For stable separation use distinct aliases and explicit database names. History is retained until manually reset. Base samples need roughly 2 MiB per day of continuous use, plus table history. Gaps represent intervals without collection.

## Build from source

On Windows x64 with the .NET 8 SDK, .NET Framework 4.8 and PowerShell 7, run `./build.ps1` from the source directory. The output is a standalone unsigned Windows executable. No NuGet packages are needed. The build embeds multiple Windows icon sizes from DrakoMonitor.png. The bundled Regular and SemiBold subsets of Inter are derived from Inter by the Inter Project Authors, licensed under SIL OFL 1.1 (Inter-OFL.txt). The Python collector is embedded as a resource, sent to Bash through SSH and run without writing a server-side script. Do not run untrusted executables.

See [Contributing](CONTRIBUTING.md) for typography and translation guidelines.

## Server tools (1.81 preview)

By default, three tabs follow Stress test in the development build. Drag tabs across rows to reorder them. Right-click a tab to pin it at the front, unpin it or reset the layout. Pinned and unpinned tabs move within their own groups. Tab order is saved locally. The stable 1.74 download does not include them.

- **Terminal** — Choose the container logs button and select a running container. The viewer loads its last 100 lines and follows new output. Stop viewing or switch tabs to end the stream. The container keeps running. For commands, type a line and press Enter. The first command opens a separate SSH shell that keeps the working directory between commands. End the session to close it. Use interactive SSH for prompts and full-screen programs. That console opens separately.
  Press Ctrl+F to search visible log history by substring. Escape clears the search field. Choose All, Errors or Warnings to filter by message level. The filter uses text markers, so unlabelled lines may be omitted. Pause freezes the display while incoming lines accumulate in a bounded buffer. Resume jumps to the newest matching lines. If the buffer rolls over, a notice indicates that older lines were dropped.
  The palette menu above the terminal offers three schemes per app theme. It also colors Docker output. Monitor remembers each theme’s choice locally. Use Ctrl with +, − or the mouse wheel to change text size, and Ctrl+0 to reset it. The separate SSH window uses its own settings.
- **Error log** — Select one hour, one day or seven days. Search the latest 200 visible system journal entries at warning severity or higher, filter by severity and refresh on demand. Times are UTC. Select an event to expand the original message (up to 2,048 characters). Common errors have short explanations. UFW blocks show the source and destination port when available. Hide UFW blocks to focus on services. Severity and UFW filters run before the 200-entry limit. Text search applies to the loaded entries only.
- **Docker** — Search by name or image, filter running containers and open their logs. Click the container name in the log header or select Docker again to return to the list. Start, stop and restart require confirmation for the selected container and host. Stopping or restarting a service interrupts its users.

The journal and Docker use the existing monitoring connection and profile permissions. No Docker permissions are granted automatically. Commands can change the server. Review log output for sensitive information before sharing it. These controls are unavailable through Monitor MCP.

## Query periods and compact reports (1.77 preview)

Use the range selector above Queries to update the four summary cards and the sortable list together. All uses cumulative PostgreSQL counters since reset. Shorter ranges use available changes, grouped by query ID across roles. A star indicates incomplete coverage. The optional collector provides up to 30 days. The table never substitutes lifetime totals for a missing range.

The Top button shows the share of total execution time spent on the three most expensive entries in the selected period, or fewer if available. Select it to clear search and isolate those entries. Amber means a mean duration of at least 100 ms. Violet highlights temporary writes. The statistics filter includes recognized monitoring patterns, which may also be used by other clients.

Expand a row to see its operation, time share and up to five recent active intervals in the local cache. Bars compare mean latency against the highest displayed mean. The arrow compares the oldest and newest displayed intervals. This is aggregated activity across roles. Individual calls and parameter values cannot be reconstructed. Copy or save a single query under its details, or use the footer for up to five entries across all filtered pages. The compact report includes the time window, coverage, IDs, costs and a short redacted pattern. Review it before sharing. Neither action sends data to an AI service.

## Cache and slow queries

PostgreSQL charts show hits between samples and shared buffer hits versus reads per second. The memory figure is the configured cluster buffer pool, not current per-database occupancy. Reads can also be served by the operating system. Older recordings have gaps for new metrics.

Queries samples numeric pg_stat_statements(false) counters about once per minute. The remote collector reads statement text on startup, at ten-minute refreshes or when an unfamiliar ID reaches the top 200. Only catalog hints and anonymized SQL patterns leave the server. Patterns replace identifiers and values, and can be unavailable for complex or oversized statements. Complex statements, aliases and permissions can leave labels ambiguous or unavailable. Select a row to see its full query ID. The short suffix is for display only. Search by operation, relation or ID and sort before paging. The list covers up to 5,000 visible top-level entries ranked by total execution time. Slow entries average at least 100 ms. Time share uses all recorded execution time in the database for visible entries. Query details are not stored in local history. With the updated optional server collector and pg_stat_statements, numeric query changes are kept in a separate private SQLite file on the host for up to 30 days, subject to a space limit (about 128 MiB with 4 KiB pages). No SQL text or parameters are archived. The latest 49 hours sync in batches on connection, up to 500,000 changes. Use Queries → Compare periods for two independent local date ranges in the past 30 days. Edit all four boundaries at minute precision. The collector sums available minute records on demand over the existing SSH connection. No earlier data can be reconstructed. In MCP, pass beforeStartUtc, beforeEndUtc, afterStartUtc and afterEndUtc to monitor_compare as ISO timestamps ending in Z. Times are floored to minutes. Compare similar durations and check coverage and partial flags. A missing row does not imply zero activity. Reapply the collector in setup to upgrade an older installation. Gaps, resets and new counters without a baseline are excluded. The server health card shows Biskvit in four poses for scores 0–25, 26–50, 51–75 and 76–100.

On a Drako host only, an administrator can opt into session metrics by creating an empty /etc/drako-monitor/session-cache.enabled file. This reads the loopback health endpoint on port 3000 once a minute. Saved lookups are estimated from the rounded session hit ratio over the last ten minutes. These overlapping windows must not be summed. Remove the marker to stop collection.

World map boundaries: Natural Earth, 1:110m Admin 0 Countries (public domain, https://www.naturalearthdata.com/). The map renders locally without online tile requests.

In Reliability, zoom with the wheel or +/−, drag to pan and use 1× to reset. Select a country, a location marker or a UFW ranking entry to inspect a snapshot of logged sources, ports, TCP attempts and packets. Sorting and paging here leave Security filters unchanged. Country estimates describe IP locations, not people. The journal covers up to 5,000 entries from the last 24 hours.
