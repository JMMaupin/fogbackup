#!/usr/bin/env python3
"""fogx-events: FOG events published for notifications (phone, desktop).

The notification service only accepts publications made on the machine it
runs on (for example, a NAS), and FOG runs on another machine: this script,
run every 15 s (fogx-events.timer), detects state changes and writes them to
/var/www/html/fogx-status/events.json (only when there are some: idle, this
script writes nothing to disk); the optional relay on the machine of
the notification service (notify/fog_notify.py) reads them over HTTPS and
publishes them.

Events (kind / state):
  backup, restore   started (In-Progress), done, failed, cancelled
  shrink            started, done, failed   (state files of fogx-shrink)
  copy              started, done, failed   (copy-<id>.json files of fogx-copy)

The file only holds host and image names, times and durations: nothing
secret. The last 50 events are kept; each event has an increasing number
(the relay remembers the last one it published).
On the first run, the existing state is only recorded (no event).
"""

import datetime
import glob
import json
import os
import subprocess
import tempfile

STATUS_DIR = "/var/www/html/fogx-status"
EVENTS = os.path.join(STATUS_DIR, "events.json")
STATE = "/var/lib/fogx/events-state.json"
KEEP = 50

TASK_KIND = {1: "restore", 2: "backup"}
TASK_STATE = {3: "started", 4: "done", 5: "cancelled", 6: "failed"}


def now():
    return datetime.datetime.now().astimezone().replace(microsecond=0)


def load(path, default):
    try:
        with open(path, encoding="utf-8") as f:
            return json.load(f)
    except (OSError, ValueError):
        return default


def save(path, data, mode=0o644):
    """Writes only when the content changes: idle, no disk write."""
    text = json.dumps(data, ensure_ascii=False, indent=1)
    try:
        with open(path, encoding="utf-8") as f:
            if f.read() == text:
                return False
    except OSError:
        pass
    d = os.path.dirname(path)
    os.makedirs(d, exist_ok=True)
    fd, tmp = tempfile.mkstemp(dir=d)
    with os.fdopen(fd, "w", encoding="utf-8") as f:
        f.write(text)
    os.chmod(tmp, mode)
    os.replace(tmp, path)
    return True


def fog_tasks():
    sql = ("SELECT t.taskID, t.taskTypeID, t.taskStateID, IFNULL(h.hostName,''), IFNULL(i.imageName,'') "
           "FROM tasks t LEFT JOIN hosts h ON h.hostID = t.taskHostID "
           "LEFT JOIN images i ON i.imageID = t.taskImageID "
           "WHERE t.taskTypeID IN (1, 2) ORDER BY t.taskID DESC LIMIT 30")
    out = subprocess.run(["mysql", "-N", "-B", "fog", "-e", sql],
                         check=True, capture_output=True, text=True).stdout
    for line in out.splitlines():
        tid, ttype, tstate, host, image = line.split("\t")
        yield int(tid), int(ttype), int(tstate), host, image


# Shrinks (fogx-shrink) and copies (fogx-copy, kind "copy") running or finished
def job_states():
    for path in glob.glob(os.path.join(STATUS_DIR, "*.json")):
        name = os.path.basename(path)
        if name in ("pxe.json", "events.json"):
            continue
        s = load(path, None)
        if isinstance(s, dict) and s.get("image") and s.get("state"):
            # a copy is followed by its file (copy-<id>.json): several copies of
            # the same backup (cancelled then made again) have the same image name
            key = s["image"] if s.get("kind", "shrink") == "shrink" else name
            yield key, s.get("kind", "shrink"), s["image"], s["state"], s.get("started", ""), s.get("from", "")


def main():
    state = load(STATE, {})
    first = not state
    tasks = state.setdefault("tasks", {})
    started_at = state.setdefault("started_at", {})
    shrinks = state.setdefault("shrink", {})
    next_id = state.setdefault("next_id", 1)
    doc = load(EVENTS, {"events": []})
    published = list(doc.get("events", []))
    events = list(published)
    t = now()

    def emit(**ev):
        nonlocal next_id
        ev["id"] = next_id
        ev["time"] = t.isoformat()
        next_id += 1
        events.append(ev)

    for tid, ttype, tstate, host, image in fog_tasks():
        key = str(tid)
        prev = tasks.get(key)
        tasks[key] = tstate
        if first or prev == tstate or tstate not in TASK_STATE:
            continue
        kind = TASK_KIND[ttype]
        st = TASK_STATE[tstate]
        if st == "started":
            started_at[key] = t.isoformat()
            emit(kind=kind, state=st, task=tid, host=host, image=image)
        else:
            minutes = None
            if key in started_at:
                d = t - datetime.datetime.fromisoformat(started_at.pop(key))
                minutes = max(1, round(d.total_seconds() / 60))
            emit(kind=kind, state=st, task=tid, host=host, image=image, minutes=minutes)

    for key, kind, image, st, started, source in job_states():
        prev = shrinks.get(key)
        shrinks[key] = [st, started]
        if first or prev == [st, started] or st not in ("running", "done", "failed"):
            continue
        if st == "running" and prev and prev[1] == started:
            continue  # same job, already announced
        ev = dict(kind=kind, state="started" if st == "running" else st, image=image)
        if kind == "copy":
            ev["source"] = source
        emit(**ev)

    # cleanup: 200 remembered tasks at most
    if len(tasks) > 200:
        for k in sorted(tasks, key=int)[:-200]:
            tasks.pop(k, None)
    state["next_id"] = next_id
    save(STATE, state, 0o600)
    # updated: time of the latest event published, not of this run
    if published != events[-KEEP:]:
        save(EVENTS, {"updated": t.isoformat(), "events": events[-KEEP:]})


if __name__ == "__main__":
    main()
