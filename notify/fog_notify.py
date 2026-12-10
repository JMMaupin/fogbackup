#!/usr/bin/env python3
"""Relay of FOG events to an HTTP notification endpoint (optional component).

The FOG server publishes its events (fogx-events, every 15 s) in
events.json: a task starts, finishes or fails, a reduced copy (fogx-shrink)
starts, is ready or fails, a copy of a backup from another FOG server
(fogx-copy) finishes or fails (its start is not notified: FogBackup follows
it live). This relay reads that file and POSTs one JSON
notification per new event to NOTIFY_URL. It runs anywhere that can reach
both: a Docker host (see compose.yaml), the FOG server itself, a PC.

  python3 fog_notify.py --loop 15      (without --loop: a single pass,
                                        unless POLL_INTERVAL is set)

Configuration, by environment variables:

  EVENTS_URL     events.json of the FOG server (required), for example
                 https://192.0.2.10/fogx-status/events.json ; a file:// URL
                 works too when the relay runs on the FOG server
  EVENTS_CA      FOG's root certificate authority (DER .cer or PEM) used to
                 check the server's HTTPS certificate; empty: the system's
                 authorities
  NOTIFY_URL     endpoint that receives the notifications (required), for
                 example http://192.0.2.20:8080/notify
  NOTIFY_TOKEN   optional: sent as "Authorization: Bearer <token>"
  NOTIFY_LINK    optional: "url" field of each notification (page to open
                 when the notification is clicked); empty: no such field
  POLL_INTERVAL  seconds between two passes; 0 or empty: a single pass
  DATA_DIR       folder of state.json and fog_notify.log (default: the
                 script's folder)

Each pass:
1. reads the events published by the FOG server;
2. posts the new ones to NOTIFY_URL (format: see README.md);
3. remembers the number of the last event handled in state.json.

First pass: nothing is posted, the last number is only remembered.
Endpoint unreachable: nothing is remembered, new try at the next pass.
Refused by the endpoint (4xx, 5xx): the event is skipped and logged.
Log: fog_notify.log in DATA_DIR, also written to the standard output.
"""

import datetime
import json
import os
import ssl
import sys
import time
import urllib.error
import urllib.request

# Time zone of the log: the TZ variable if set (a POSIX rule such as
# "CET-1CEST,M3.5.0,M10.5.0/3" works even without the time zone database,
# which the Alpine image lacks)
if os.environ.get("TZ") and hasattr(time, "tzset"):
    time.tzset()

HERE = os.path.dirname(os.path.abspath(__file__))
EVENTS_URL = os.environ.get("EVENTS_URL", "").strip()
EVENTS_CA = os.environ.get("EVENTS_CA", "").strip()
NOTIFY_URL = os.environ.get("NOTIFY_URL", "").strip()
NOTIFY_TOKEN = os.environ.get("NOTIFY_TOKEN", "").strip()
NOTIFY_LINK = os.environ.get("NOTIFY_LINK", "").strip()
DATA_DIR = os.environ.get("DATA_DIR", "").strip() or HERE
STATE_FILE = os.path.join(DATA_DIR, "state.json")
LOG_FILE = os.path.join(DATA_DIR, "fog_notify.log")


def log(msg):
    line = "%s %s\n" % (datetime.datetime.now().strftime("%Y-%m-%d %H:%M:%S"), msg)
    sys.stdout.write(line)
    sys.stdout.flush()
    with open(LOG_FILE, "a", encoding="utf-8") as f:
        f.write(line)
    # bounded log: about 2000 lines
    if os.path.getsize(LOG_FILE) > 400_000:
        with open(LOG_FILE, encoding="utf-8") as f:
            keep = f.readlines()[-1000:]
        with open(LOG_FILE, "w", encoding="utf-8") as f:
            f.writelines(keep)


def check_config():
    missing = [name for name, value in (("EVENTS_URL", EVENTS_URL), ("NOTIFY_URL", NOTIFY_URL)) if not value]
    if missing:
        raise SystemExit("fog_notify: missing environment variable(s): " + ", ".join(missing))
    if EVENTS_CA and not os.path.isfile(EVENTS_CA):
        raise SystemExit("fog_notify: EVENTS_CA not found: " + EVENTS_CA)
    os.makedirs(DATA_DIR, exist_ok=True)


def fetch_events():
    if EVENTS_CA:
        # FOG's DER certificate converted on the fly (ssl only accepts PEM)
        with open(EVENTS_CA, "rb") as f:
            raw = f.read()
        pem = raw.decode() if raw.startswith(b"-----") else ssl.DER_cert_to_PEM_cert(raw)
        ctx = ssl.create_default_context(cadata=pem)
    else:
        ctx = ssl.create_default_context()
    with urllib.request.urlopen(EVENTS_URL, timeout=10, context=ctx) as r:
        return json.load(r).get("events", [])


def describe(ev):
    """Notification (dict posted to NOTIFY_URL) for an event, or None."""
    kind, state = ev.get("kind"), ev.get("state")
    host, image = ev.get("host") or "a PC", ev.get("image") or ""
    minutes = ev.get("minutes")
    took = (" · about %d min" % minutes) if minutes else ""
    if kind in ("backup", "restore"):
        what = "Backup" if kind == "backup" else "Restore"
        tag = "task-%s" % ev.get("task")
        if state == "started":
            body = ("Saving Windows and its boot partitions." if kind == "backup"
                    else "Writing %s to the disk." % (image or "the backup"))
            return dict(title="FOG · %s started" % what, body="%s · %s" % (host, body),
                        emoji="⏳", tag=tag, urgency="low")
        if state == "done":
            body = ("%s · %s%s" % (host, image, took)) if image else host + took
            return dict(title="FOG · %s finished" % what, body=body, emoji="✅", tag=tag)
        if state == "failed":
            return dict(title="FOG · %s failed" % what,
                        body="%s · see the PC's screen. %s" % (
                            host, "Windows was not changed." if kind == "backup" else "Check that Windows starts."),
                        emoji="❌", tag=tag, urgency="high")
        return None  # cancelled: wanted by the user, nothing to say
    if kind == "shrink":
        tag = "shrink-%s" % image
        if state == "started":
            return dict(title="FOG · Reduced copy started", body="%s · about 20 min on the FOG server" % image,
                        emoji="⏳", tag=tag, urgency="low")
        if state == "done":
            return dict(title="FOG · Reduced copy ready", body="%s-small · ready for a smaller disk" % image,
                        emoji="✅", tag=tag)
        if state == "failed":
            return dict(title="FOG · Reduced copy failed", body="%s · see /var/log/fogx-shrink.log on the FOG server" % image,
                        emoji="❌", tag=tag, urgency="high")
    if kind == "copy":
        tag = "copy-%s" % image
        source = ev.get("source") or "another server"
        if state == "done":
            return dict(title="FOG · Backup copied", body="%s · from %s, checked" % (image, source),
                        emoji="✅", tag=tag)
        if state == "failed":
            return dict(title="FOG · Backup copy failed", body="%s · from %s · see FogBackup" % (image, source),
                        emoji="❌", tag=tag, urgency="high")
        return None  # start: FogBackup follows the copy live
    return None


def publish(note):
    payload = dict(note, source="FOG")
    if NOTIFY_LINK:
        payload["url"] = NOTIFY_LINK
    headers = {"Content-Type": "application/json"}
    if NOTIFY_TOKEN:
        headers["Authorization"] = "Bearer " + NOTIFY_TOKEN
    req = urllib.request.Request(NOTIFY_URL, data=json.dumps(payload).encode(), method="POST", headers=headers)
    try:
        with urllib.request.urlopen(req, timeout=5) as r:
            return r.status, r.read().decode(errors="replace")[:200]
    except urllib.error.HTTPError as e:
        return e.code, e.read().decode(errors="replace")[:200]


def delivered(answer):
    """Short note on the endpoint's answer for the log: number of devices
    reached when the answer is JSON with a "sent" field."""
    try:
        sent = json.loads(answer).get("sent")
    except (ValueError, AttributeError):
        return ""
    return ": %d device(s)" % sent if isinstance(sent, int) else ""


def main():
    try:
        with open(STATE_FILE, encoding="utf-8") as f:
            state = json.load(f)
    except (OSError, ValueError):
        state = None
    try:
        events = fetch_events()
    except Exception as e:  # FOG server off, network: new try at the next pass
        log("FOG server unreachable: %s" % e)
        return 0
    last = max([e.get("id", 0) for e in events] or [0])
    if state is None:
        state = {"last_id": last}
        log("first pass: last event %d remembered, nothing posted" % last)
    elif last < state["last_id"]:
        # the FOG server's state was reset: its numbers start again from 1
        log("FOG server numbering restarted (%d < %d): realigned, nothing posted" % (last, state["last_id"]))
        state["last_id"] = last
    else:
        for ev in sorted((e for e in events if e.get("id", 0) > state["last_id"]), key=lambda e: e["id"]):
            note = describe(ev)
            if note:
                try:
                    status, answer = publish(note)
                except Exception as e:  # endpoint down: try again later
                    log("endpoint unreachable (%s), event %d kept for the next pass" % (e, ev["id"]))
                    break
                if 200 <= status < 300:
                    log("event %d posted (%s %s)%s" % (ev["id"], ev.get("kind"), ev.get("state"), delivered(answer)))
                else:
                    log("event %d refused by the endpoint: %s %s" % (ev["id"], status, answer))
            state["last_id"] = ev["id"]
    tmp = STATE_FILE + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(state, f)
    os.replace(tmp, STATE_FILE)
    return 0


def loop(seconds):
    log("relay started, one pass every %d s" % seconds)
    while True:
        try:
            main()
        except Exception as e:  # never stop the container for a failed pass
            log("pass failed: %s" % e)
        time.sleep(seconds)


if __name__ == "__main__":
    check_config()
    if len(sys.argv) == 3 and sys.argv[1] == "--loop":
        loop(int(sys.argv[2]))
    interval = os.environ.get("POLL_INTERVAL", "").strip()
    if interval and int(interval) > 0:
        loop(int(interval))
    sys.exit(main())
