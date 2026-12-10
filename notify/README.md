# FOG notifications (optional)

Start, end and failure of FOG backups, restores, reduced copies and copies
between FOG servers, sent as
notifications to any HTTP endpoint: a push service, a chat webhook behind a
small adapter, a home automation server… Nothing else in fogx depends on it.

| Notification | When |
| --- | --- |
| ⏳ `FOG · Backup started` / `Restore started` | the FOG task becomes active (PC started on FOS) |
| ✅ `FOG · Backup finished` / `Restore finished` | task finished: PC, image, duration |
| ❌ `FOG · Backup failed` / `Restore failed` | task failed (high urgency) |
| ⏳ ✅ ❌ `FOG · Reduced copy …` | `fogx-shrink` started, ready, failed |
| ✅ ❌ `FOG · Backup copied` / `Backup copy failed` | `fogx-copy` finished (backup, source server, checked) or failed (high urgency); its start sends nothing, FogBackup follows it live |

The end replaces the start (same `tag`). A cancelled task sends nothing.

## How it works

```text
FOG server: fogx-events (15 s) ──► /var/www/html/fogx-status/events.json
                                          │ HTTPS (FOG's root authority)
relay: fog_notify.py (15 s) ◄─────────────┘ ──► POST NOTIFY_URL ──► phone, PC…
```

- **FOG server**: [../fos-extension/server/fogx-events.py](../fos-extension/server/fogx-events.py)
  (`/usr/local/sbin/fogx-events`, `fogx-events.timer`) spots the state
  changes of FOG tasks (types 1 and 2, deploy and capture) and of the
  `fogx-shrink` and `fogx-copy` status files, and keeps the last 50 numbered events in
  `events.json` (host and image names, times, durations: nothing secret),
  which FogBackup's Activity screen also reads.
  State: `/var/lib/fogx/events-state.json`.
- **Relay**: [fog_notify.py](fog_notify.py), standard library only
  (Python 3.8 or later), one pass every `POLL_INTERVAL` seconds. It runs
  wherever it can reach both the FOG server and the endpoint: a Docker host
  ([compose.yaml](compose.yaml), for example on a NAS), the FOG server itself
  (as a systemd service, with `EVENTS_URL=file:///var/www/html/fogx-status/events.json`),
  or any machine with Python.

First pass of the relay: nothing is posted, the last event number is only
remembered. Endpoint down: the event is kept for the next pass. Endpoint
refusing the event (any status other than 2xx): the event is skipped and
logged. FOG server off: logged, nothing else.

## Configuration

Environment variables only: the relay does not read fogx's `site.conf`.
One relay per FOG server (one `EVENTS_URL`).

| Variable | Required | Meaning |
| --- | --- | --- |
| `EVENTS_URL` | yes | `events.json` of the FOG server, e.g. `https://192.0.2.10/fogx-status/events.json` |
| `EVENTS_CA` | no | FOG's root certificate authority (the DER `.cer` from `https://<FOG server>/fog/management/other/ca.cert.der`, or PEM), to check the server's HTTPS certificate. Empty: the system's authorities |
| `NOTIFY_URL` | yes | endpoint that receives the notifications (HTTP POST) |
| `NOTIFY_TOKEN` | no | sent as `Authorization: Bearer <token>`; keep it in a file readable by the relay only (`.env`, mode 600) |
| `NOTIFY_LINK` | no | value of the `url` field (page to open when the notification is clicked); empty: field omitted |
| `POLL_INTERVAL` | no | seconds between two passes; empty or 0: a single pass (for cron). `--loop <seconds>` on the command line does the same |
| `DATA_DIR` | no | folder of `state.json` (last event handled) and `fog_notify.log`; default: the script's folder |
| `TZ` | no | time zone of the log lines; a POSIX rule (`UTC0`, `CET-1CEST,M3.5.0,M10.5.0/3`) works without the time zone database |

Single pass by hand:

```sh
EVENTS_URL=https://192.0.2.10/fogx-status/events.json EVENTS_CA=./fog-root-ca.cer \
NOTIFY_URL=http://192.0.2.20:8080/notify python3 fog_notify.py
```

With Docker: copy `compose.yaml`, `fog_notify.py` and `fog-root-ca.cer` to
a folder of the Docker host, create `data/` there, put `NOTIFY_TOKEN=…` in
`.env` if needed, adjust the addresses, then `docker compose up -d`. To
change the script afterwards: replace `fog_notify.py`, then
`docker compose restart`.

## Format of the POST

One request per event, `Content-Type: application/json` (non-ASCII characters
escaped as `\uXXXX`):

```json
{
  "title": "FOG · Backup finished",
  "body": "PC-01 · PC-01-os-2026-01-15-0930 · about 4 min",
  "emoji": "✅",
  "tag": "task-42",
  "urgency": "high",
  "source": "FOG",
  "url": "/"
}
```

| Field | Always | Meaning |
| --- | --- | --- |
| `title` | yes | short title, `FOG · <what> <state>` |
| `body` | yes | the message: PC, image, duration or advice |
| `emoji` | yes | ⏳ started, ✅ finished, ❌ failed; the title does not repeat it |
| `tag` | yes | `task-<FOG task id>`, `shrink-<image>` or `copy-<image>`: the end of an operation has the same tag as its start, so a receiver that supports it replaces the first notification by the second |
| `urgency` | no | level: `low` (started) or `high` (failed); absent: normal |
| `source` | yes | always `FOG` |
| `url` | no | `NOTIFY_LINK`, when set |

Any 2xx answer counts as delivered. If the answer is JSON with a numeric
`sent` field, the log shows it as the number of devices reached.

An endpoint with another format (ntfy, Gotify, a chat webhook…) needs a small
adapter, or a change to `publish()` in `fog_notify.py`.

## Changing the events

New events: produce them in `fogx-events.py` (FOG server), describe them in
`describe()` of `fog_notify.py`. Event fields in `events.json`: `id`
(increasing), `time`, `kind` (`backup`, `restore`, `shrink`, `copy`), `state`
(`started`, `done`, `failed`, `cancelled`), `task`, `host`, `image`,
`minutes`, `source` (copies: name of the source server).
