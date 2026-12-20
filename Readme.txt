## Connect your first server

1. Use Windows 10 or 11 x64 with .NET Framework 4.8 and the OpenSSH client. The Linux server needs Bash, Python 3.8 or newer, procfs and sysfs. Use an account with only the permissions you need.
2. Choose **Set up SSH**. Paste `monitor@server.example` or enter the host and SSH username separately. Adjust the port under **Port, name and WSL** if needed.
3. Choose an OpenSSH **private key** on your PC. Do not select the .pub file or the SSH configuration file. For an encrypted key, unlock it with ssh-agent first. You can also select **Use ssh-agent or default keys**.
4. For an unfamiliar server, expand **First connection verification** and choose **Verify host key**. Compare the fingerprint with the owner through a trusted channel. Stop if it differs. Verification opens a separate short session.
5. Choose **Connect via SSH**. Rates appear after the second sample. **Disconnect** ends the session. The app does not reconnect in a loop.

For PostgreSQL, install psql on the remote host. Configure a local database role that can read the statistics you need. When more than one database is found, select one under **PostgreSQL and backups**. Query IDs require pg_stat_statements.

Select a chart range from 5 minutes to 24 hours. Use **Earlier** to browse saved days and **Current metrics** to return. Tables, Queries and Services always show the live connection. Opening them exits the archive. Scroll with a wheel, touchpad, touch or keyboard. High contrast mode keeps the system scrollbar.

## Settings and keyboard shortcuts

Open the gear at the top right. Choose **Add connection** to save a second Linux server without ending your current session. Choose **Switch** on the saved server to close the current SSH session and connect to the new server. Only one connection is active at a time. Each target keeps its own history. Use **Edit** on an inactive profile to update its settings.

| Shortcut | Action |
| --- | --- |
| Ctrl + , | Open settings |
| Ctrl + N | Add a connection |
| Ctrl + L | Choose a language |
| Ctrl + 1 to 7 | Switch tabs |
| Ctrl + 0 | Return to current metrics |
| Ctrl + T | Toggle always on top |
| Esc | Close the current dialog |


## Language

Open **Settings → Language** to switch without ending SSH. The initial language follows Windows, with English as the fallback. Available languages are English, Russian, Ukrainian, Polish, Spanish, German, French, Portuguese, Italian and Simplified Chinese. Some translations are machine-assisted. Corrections are welcome in `languages.tsv`.

## Move to another PC

Under **Move to another PC**, select **Save profile**. On the new PC, choose **Open profile** and review the host, files and sudo setting. A .drakomonitor file contains plain-text connection metadata. Keep it private. It contains no private key material or history. For a Windows key, provide the key separately next to the profile or choose its local path. For WSL, provision the SSH client and matching files in the Linux user's .ssh directory first. Only load trusted profiles.

## Permissions and privacy

The SSH account runs the embedded Python collector. The monitor does not install a background process. Do not enable sudo unless you trust the server and have reviewed its permissions.


- Linux CPU, memory, disk usage and throughput, default-route interface, process groups and network traffic. Restricted procfs, overlay filesystems, containers, alternative network configurations and missing utilities can limit the available data.
- PostgreSQL 14+ uses local psql, read-only transactions and short statement timeouts. Configure a local role and port when required. If discovery finds multiple user databases, select one by name. No database passwords are requested or copied. Some columns require statistics permissions. Query identifiers require pg_stat_statements. Numbers include monitoring activity.
- Docker stats use local Docker CLI and systemd cgroup v2 paths. Nginx uses the default access log path, standard quoted request format and aggregates only new entries. Systemd services and timers are optional.
- The security tab reads the last 24 hours of available OpenSSH journal entries, limited to 5,000 records. Accepted authentication and explicit authentication failures are counted. This cannot identify people behind shared SSH accounts. It does not count every port connection as an SSH attempt. Recent successful logins are not written to the numeric cache.
- Website bursts are observed runs of at least 100 HTTP requests per second on average over a sample. They are not proof of an attack. The optional OVHcloud Canada report uses a separate manual request to the [VAC events API](https://developers.ca.ovhcloud.com/reference/security/anti-ddos/observability/). Enter your own public IPv4 and a short-lived read-only bearer token in the local dialog. The token is used in memory for that request. No cloud credentials are bundled. The report is a snapshot for the selected IP, not continuous coverage. Counts are detections, not attribution. [Provider coverage](https://docs.ovhcloud.com/en/guides/bare-metal-cloud/dedicated-servers/network-security-dashboard).

## Track disk space

**Overview** and **Server** chart used space separately from disk read and write speeds. **Server** also charts database size when PostgreSQL metrics are available. Wide windows show three columns.

Hover over a chart to inspect a sample in local time. The disk chart shows used and available space, the percentage used and the change since the previous sample. The amber diamond marks the largest absolute change between consecutive samples in view. The vertical scale fits the observed range so small changes remain visible. Gaps stay blank. No change is calculated across a disconnect.

## Local data

The most recently selected connection is shown on startup. Existing single-server settings are imported when you save a connection. Launch with --first-run to practice entering connection details without overwriting saved settings. This uses a separate history folder. Settings include the key path and optional WSL profile, never the key file. Settings and numerical history are stored under the current Windows user's LocalAppData/DrakoMonitor, outside the release. Daily history files use UTC. Chart times use the PC clock. Each target gets a separate history derived from its host, SSH account, port, database selection and WSL configuration. For stable separation use distinct aliases and explicit database names. History is retained until manually reset and needs roughly 2 MiB per day of continuous use. Gaps represent intervals without collection.

