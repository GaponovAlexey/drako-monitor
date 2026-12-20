<img src="DrakoMonitor.png" align="right" width="84" alt="Drako Monitor">

# Drako Monitor 1.4

Монитор Linux и PostgreSQL для Windows. Показывает загрузку сервера, работу базы, службы и входы по SSH. Обновляет данные каждые 10 секунд и хранит историю на вашем ПК. На сервере не требуется отдельная служба.

**[Скачать EXE для Windows x64](https://github.com/GaponovAlexey/drako-monitor/releases/latest/download/Drako-Monitor.exe)** · [Архивы и контрольные суммы](https://github.com/GaponovAlexey/drako-monitor/releases/latest) · [Инструкция на русском](Readme.txt) · [MIT](LICENSE)

## Как подключиться

1. На Windows 10 или 11 x64 нужны .NET Framework 4.8 и клиент OpenSSH Windows либо настроенный SSH в WSL. На Linux нужны Bash и Python 3.8 или новее. Для статистики PostgreSQL 14+ нужен локальный psql с правом чтения статистики.
2. Запустите EXE. Для нового сервера введите в поле адреса `user@server.example` или `ssh user@server.example`. При необходимости укажите порт в разделе «Порт, название и WSL».
3. Нажмите «Выбрать ключ» и выберите закрытый ключ OpenSSH. Для ключа с паролем сначала настройте ssh-agent. Если вместо ключа у вас профиль WSL, укажите его в разделе WSL и введите имя сервера из этого профиля.
4. При первом входе откройте «Проверка сервера при первом входе» и сверьте отпечаток с владельцем сервера по независимому каналу. Если отпечаток отличается, остановитесь.
5. Нажмите «Войти по SSH». После второго замера появятся скорости. Кнопка «Отключить» завершит SSH-сеанс. Если сервер доступен, но база не отображается, проверьте имя базы, роль и порт в разделе PostgreSQL.

## Как перейти на другой компьютер

В настройках подключения откройте «Перенос на другой ПК» и нажмите «Сохранить профиль». На другом ПК запустите EXE, нажмите «Открыть профиль», выберите свой файл `.drakomonitor` и проверьте параметры перед входом. При уже открытой сводке сначала нажмите «Настройки».

- Настройки Windows и история остаются локальными. В переносимом файле хранятся адрес или псевдоним, параметры базы, выбор клиента, пути или имена файлов и настройка sudo. **Не публикуйте этот файл**. Открывайте только собственные профили на доверенном ПК.
- Программа не переносит закрытые ключи, пароли, базу данных или историю. Для Windows она ищет выбранный ключ по имени рядом с профилем. Чтобы выбрать другой путь, нажмите «Изменить». Если используете агент, заранее загрузите в него ключ.
- Для WSL на новом ПК заранее настройте совместимый клиент, SSH-профиль, доверенные ключи сервера и доступ к ключу пользователя в Linux. Если клиент и сервер не согласовали алгоритм, проверьте выбранный клиент и профиль. Обычная копия EXE не устанавливает WSL.
- Для сборки запустите `./build.ps1` в PowerShell 7 с .NET SDK 8 и .NET Framework 4.8. Код доступен по MIT, шрифт Inter распространяется по [SIL OFL](Inter-OFL.txt).

## English

A small Windows desktop monitor for a Linux host and local PostgreSQL. The Windows interface is in Russian. It uses one SSH connection per session, does not install a server daemon and has no telemetry backend. MIT licensed.

### Quick start

1. Use Windows 10/11 x64, .NET Framework 4.8 and the Windows OpenSSH client. The remote host needs Bash, Python 3.8 or newer, Linux procfs and sysfs. Only use trusted hosts, clients and SSH profiles.
2. Select an existing profile on this PC or enter the address and username. You can paste `user@host`, `ssh user@host` or `user@host:port` into the address field. Select a private key or explicitly choose the agent/default identities. Unlock encrypted identities using ssh-add in advance. The Windows picker can import simple direct Host entries from the current user's .ssh/config. It only uses literal connection fields and skips complex configurations (including wildcard or Include files). Windows SSH runs with -F none. For WSL, choose a Linux key or a trusted Linux SSH configuration and its host alias under **Порт, название и WSL**. Check the detected distribution and client. A profile file is not a private key. After a failed attempt **Исправить вход** brings back the form.
3. For a new host, expand **Проверка сервера при первом входе** and use **Сверить ключ сервера**. Check the fingerprint independently before accepting. This runs a separate interactive OpenSSH connection that immediately exits. If a fingerprint changes unexpectedly, stop and investigate. Monitoring uses strict host key checking and public key login.
4. Click **Войти по SSH**. Use a dedicated account with the least permissions needed. The SSH account can run the collector with its existing privileges. Optional sudo is disabled by default. Never grant broad admin rights just to display a graph.
5. Click **Отключить** to end the session. No automatic reconnect. Each login may trigger an alert on monitored hosts.

### Moving between PCs

Choose **Перенос на другой ПК → Сохранить профиль**, then **Открыть профиль** on the destination PC. Review the target, SSH files and sudo setting before login. A .drakomonitor file contains plain-text connection metadata. Keep it private and only load files you trust. Windows key files are resolved by name next to the profile. WSL requires an already configured Linux SSH client and matching files in the user's .ssh directory. The profile carries no key material or history.

## Optional metrics

- Linux CPU, memory, disk usage and throughput, default-route interface, process groups and network traffic. Restricted procfs, overlay filesystems, containers, alternative network configurations and missing utilities can limit the available data.
- PostgreSQL 14+ uses local psql, read-only transactions and short statement timeouts. Configure a local role and port when required. If discovery finds multiple user databases, select one by name. No database passwords are requested or copied. Some columns require statistics permissions. Query identifiers require pg_stat_statements. Numbers include monitoring activity.
- Docker stats use local Docker CLI and systemd cgroup v2 paths. Nginx uses the default access log path, standard quoted request format and aggregates only new entries. Systemd services and timers are optional.
- The security tab reads the last 24 hours of available OpenSSH journal entries, limited to 5,000 records. Accepted authentication and explicit authentication failures are counted. This cannot identify people behind shared SSH accounts. It does not count every port connection as an SSH attempt. Recent successful logins are not written to the numeric cache.
- Website bursts are observed runs of at least 100 HTTP requests per second on average over a sample. They are not proof of an attack. The optional OVHcloud Canada report uses a separate manual request to the [VAC events API](https://developers.ca.ovhcloud.com/reference/security/anti-ddos/observability/). Enter your own public IPv4 and a short-lived read-only bearer token in the local dialog. The token is used in memory for that request. No cloud credentials are bundled. The report is a snapshot for the selected IP, not continuous coverage. Counts are detections, not attribution. [Provider coverage](https://docs.ovhcloud.com/en/guides/bare-metal-cloud/dedicated-servers/network-security-dashboard).

## Local data

Only the most recently saved connection is selected on normal startup. Launch with --first-run to practice entering connection details without overwriting saved settings. This uses a separate history folder. Settings include the key path and optional WSL profile, never the key file. Settings and numerical history are stored under the current Windows user's LocalAppData/DrakoMonitor, outside the release. Daily history files use UTC. Chart times use the PC clock. Each target gets a separate history derived from its host, SSH account, port, database selection and WSL configuration. For stable separation use distinct aliases and explicit database names. History is retained until manually reset and needs roughly 2 MiB per day of continuous use. Gaps represent intervals without collection.

Do not distribute your profile, logs, history or screenshots. Only distribute the reviewed release archive. The optional developer --capture mode initiates a connection using the saved profile and writes diagnostic images and a receipt to the local application directory, excluding the security view.

## Build

On Windows x64 with the .NET 8 SDK, .NET Framework 4.8 and PowerShell 7, run `./build.ps1` from the source directory. The output is a standalone unsigned Windows executable. No NuGet packages are needed. The build embeds multiple Windows icon sizes from DrakoMonitor.png. The bundled Regular and SemiBold subsets of Inter are derived from Inter by the Inter Project Authors, licensed under SIL OFL 1.1 (Inter-OFL.txt). The Python collector is embedded as a resource, sent to Bash through SSH and run without writing a server-side script. Do not run untrusted executables.

## По-русски

Пошаговое подключение и описание вкладок — в [инструкции](Readme.txt).
