<h1 align="center"><img src="DrakoMonitor.png" width="60" alt=""><br>Drako Monitor</h1>

A portable Windows dashboard for Linux and PostgreSQL. Follow load, database activity and service health over one SSH connection per host. Samples refresh every 10 seconds. An optional collector keeps up to 30 days of minute history while your PC is off.

[**Download for Windows x64**](https://github.com/GaponovAlexey/drako-monitor/releases/latest/download/Drako-Monitor.exe) · [Releases and checksums](https://github.com/GaponovAlexey/drako-monitor/releases) · [MIT license](LICENSE)

## Overview

Check server health, investigate changes in disk space and review recent SSH logins.

[![Overview and health insights](screenshots/overview.png)](screenshots/overview.png)

## Get started

1. Download the executable on Windows 10 or 11 x64 with .NET Framework 4.8 and OpenSSH.
2. Open **Settings → Add connection** and enter your Linux host, username and SSH key. Verify the host fingerprint before accepting it.
3. Choose **Connect via SSH**. Add PostgreSQL details for database metrics. Review the [optional setup steps](GUIDE.md#automatic-setup) before enabling server changes.

**Try it offline** with `./Drako-Monitor.exe --demo --lang=en` in PowerShell. All previews use synthetic data. Select a screenshot to open it at full size.

## Find the source of a slowdown

| Server | PostgreSQL |
| --- | --- |
| Track CPU, memory, disk I/O, traffic and API response times. | Compare cache hits, sessions, transactions and writes. |
| [![Server resources](screenshots/server.png)](screenshots/server.png) | [![PostgreSQL activity](screenshots/postgresql.png)](screenshots/postgresql.png) |
| **Tables** | **Queries** |
| Sort by size, growth and activity to plan maintenance. | Rank calls by cost and compare two time windows. |
| [![Table sizes](screenshots/tables.png)](screenshots/tables.png) | [![Query cost and share](screenshots/queries.png)](screenshots/queries.png) |

## Check operations and access

| Services | Security |
| --- | --- |
| Inspect services, backups and Docker containers. | Review SSH logins, firewall blocks and listening ports. |
| [![Services](screenshots/services.png)](screenshots/services.png) | [![SSH and firewall events](screenshots/security.png)](screenshots/security.png) |

### Terminal, error log and Docker

Run commands in a separate SSH session, search recent system errors and follow container logs. Commands and container actions can change the server. [Read how each tool works](GUIDE.md#server-tools).

| Terminal | Docker |
| --- | --- |
| Type a command or select a shortcut to edit it first. | Restart and stop ask for confirmation. |
| [![SSH terminal](screenshots/terminal.png)](screenshots/terminal.png) | [![Docker containers](screenshots/docker.png)](screenshots/docker.png) |

[![Error log](screenshots/error-log.png)](screenshots/error-log.png)

### VPN

Choose an optional VPN exit server and DNS mode. Run manual speed tests with or without the VPN.

[![VPN settings](screenshots/vpn.png)](screenshots/vpn.png)

### Reliability

Check backup age, certificate expiry, hourly patterns and approximate network locations.

[![Hourly load and network map](screenshots/reliability.png)](screenshots/reliability.png)

## Stress test

Watch throughput, latency and resource use across four load levels. Export the results to compare runs. Real load repeats your application's own most frequent queries on a temporary copy of your database, kept on the same server and deleted afterwards. After a sudden power loss the copy stays on the server's disk until the system empties /tmp at the next start. The guide explains [how to remove it by hand](GUIDE.md#postgresql-load-test). Other workloads use synthetic data. Every test runs in a temporary PostgreSQL instance and shares CPU and disk with your services. Prefer a staging host. Queued actions do not predict concurrent users.

[![Simulated benchmark and completed report](screenshots/stress-test.png)](screenshots/stress-test.png)

## Control what you share

Basic monitoring uses SSH. VPN, server history and [local MCP access](GUIDE.md#local-mcp-for-desktop-agents) are optional. Agents need a separate permission to start a load test. Your AI client may forward tool results to its provider. Keep pairing credentials private.

[User guide](GUIDE.md) · [Setup and permissions](GUIDE.md#permissions-and-privacy) · [Build from source](GUIDE.md#build-from-source) · [Contributing](CONTRIBUTING.md)
