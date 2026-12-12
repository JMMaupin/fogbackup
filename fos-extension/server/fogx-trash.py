#!/usr/bin/env python3
"""fogx-trash: trash of this server's FOG backups (30 days).

FogBackup (0.11.0) has no right to edit an image (no image.edit in the
FogBackup role); it does not need one:

  Move to trash  FogBackup deletes the image RECORD (image.delete; FOG's API
                 touches no file). This script sees that a known record is
                 gone while its folder exists: it moves the folder to
                 <storage>/.fogx-trash/<key>/ (a plain rename, same file
                 system) and keeps the original record.
  Put back       FogBackup creates a request record whose description starts
                 with "[fogx-untrash] <key>"; the script moves the folder back
                 and rewrites that record with every field of the original
                 (name, path, description, sizes, dates...).
  Delete now     request record "[fogx-purge] <key>": the folder is deleted
                 for good, then the request record.
  30 days        an entry older than KEEP_DAYS is deleted for good.

An image deleted in FOG's web interface without its files goes through the
trash too. Never touched: an unknown folder (no known record pointed to it),
a folder still used by another record, a copy in progress of fogx-copy
(record "[fogx-...", state /var/lib/fogx/copy/).

Run every 15 s (fogx-trash.timer), as root. A snapshot of the images table is
kept at each run (/var/lib/fogx/trash/snapshot.json): it provides the record
of a deleted image.
State for FogBackup: /var/www/html/fogx-status/trash.json (entries, latest
actions, outcome of the requests; image names and dates only).
Log: /var/log/fogx-trash.log. Entries: /var/lib/fogx/trash/items/.
"""

import datetime
import fcntl
import glob
import json
import os
import re
import shutil
import socket
import subprocess
import sys
import tempfile
import time

STATUS = "/var/www/html/fogx-status/trash.json"
STATE_DIR = "/var/lib/fogx/trash"
ITEMS_DIR = os.path.join(STATE_DIR, "items")
SNAPSHOT = os.path.join(STATE_DIR, "snapshot.json")
PENDING = os.path.join(STATE_DIR, "pending.json")
RECENT = os.path.join(STATE_DIR, "recent.json")
COPY_STATE_DIR = "/var/lib/fogx/copy"
MOUNT_DIR = "/run/fogx-trash"
LOCK = "/run/lock/fogx-trash.lock"
LOG = "/var/log/fogx-trash.log"
TRASH = ".fogx-trash"
KEEP_DAYS = 30
PENDING_DAYS = 1                # deleted record whose folder stays unreachable: given up after 1 day
UNTRASH = "[fogx-untrash] "
PURGE = "[fogx-purge] "
KEEP_RECENT = 30
KEEP_RESULTS = 20
SAFE_NAME = re.compile(r"^[A-Za-z0-9._-]+$")
SAFE_KEY = re.compile(r"^[A-Za-z0-9._-]+(~[0-9]+)?$")
RESERVED = {"dev", "postdownloadscripts", ".", "..", TRASH}

# Messages meant for FogBackup (results, RuntimeError) are shown as they are.


def now():
    return datetime.datetime.now().astimezone().replace(microsecond=0)


def log(msg):
    with open(LOG, "a", encoding="utf-8") as f:
        f.write("%s %s\n" % (now().strftime("%F %T"), msg))


def save_json(path, data, mode=0o644):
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


def load_json(path, default):
    try:
        with open(path, encoding="utf-8") as f:
            return json.load(f)
    except (OSError, ValueError):
        return default


# ------------------------------------------------------------ FOG database

def sql(query):
    out = subprocess.run(["mysql", "-N", "-B", "fog", "-e", query],
                         check=True, capture_output=True, text=True).stdout
    return [line.split("\t") for line in out.splitlines()]


def text_literal(s):
    """SQL string with nothing to escape: UNHEX('...')."""
    return "CONVERT(UNHEX('%s') USING utf8mb4)" % s.encode("utf-8").hex()


def value_literal(v):
    return "NULL" if v is None else text_literal(v)


def image_columns():
    return [r[0] for r in sql("SHOW COLUMNS FROM images")]


def read_images(columns):
    """Every image record, each column as text (None for NULL), with the
    storage group and the master node of each one."""
    enc = ", ".join("IF(`%s` IS NULL, 'N', CONCAT('V', HEX(CAST(`%s` AS CHAR))))" % (c, c) for c in columns)
    rows = {}
    for r in sql("SELECT %s FROM images" % enc):
        row = {}
        for c, v in zip(columns, r):
            row[c] = None if v == "N" else bytes.fromhex(v[1:]).decode("utf-8", "replace")
        rows[row["imageID"]] = row
    for iid, group, host, root in sql(
            "SELECT a.igaImageID, a.igaStorageGroupID, m.ngmHostname, m.ngmRootPath FROM imageGroupAssoc a "
            "JOIN nfsGroupMembers m ON m.ngmGroupID = a.igaStorageGroupID "
            "AND m.ngmIsMasterNode = '1' AND m.ngmIsEnabled = '1' ORDER BY a.igaPrimary DESC"):
        if iid in rows and "_host" not in rows[iid]:
            rows[iid].update(_group=group, _host=host, _root=root)
    return rows


def delete_request(image_id):
    """Request record handled: removed (never an ordinary record)."""
    sql("DELETE FROM images WHERE imageID = %d AND imageDesc LIKE '[fogx-%%'; "
        "DELETE FROM imageGroupAssoc WHERE igaImageID = %d AND NOT EXISTS "
        "(SELECT 1 FROM images WHERE imageID = %d)" % (image_id, image_id, image_id))


# ------------------------------------------------------------ storage

def own_addresses():
    addrs = {"127.0.0.1", "localhost", socket.gethostname()}
    try:
        out = subprocess.run(["hostname", "-I"], capture_output=True, text=True).stdout
        addrs.update(out.split())
    except OSError:
        pass
    return addrs


mounted = {}


def storage_root(host, root):
    """Root of the master storage: local, or mounted over NFS (read-write)."""
    if not host or not root:
        raise RuntimeError("no storage node known for this backup")
    if host in own_addresses():
        return root
    key = "%s:%s" % (host, root)
    if key in mounted:
        return mounted[key]
    where = os.path.join(MOUNT_DIR, "s%d" % len(mounted))
    os.makedirs(where, exist_ok=True)
    if os.path.ismount(where):
        subprocess.run(["umount", where], capture_output=True)
    last = ""
    for opts in ("rw,hard,vers=3", "rw,hard"):
        r = subprocess.run(["mount", "-t", "nfs", "-o", opts, key, where], capture_output=True, text=True)
        if r.returncode == 0:
            mounted[key] = where
            return where
        last = (r.stderr or r.stdout).strip()
    raise RuntimeError("cannot reach the storage %s: %s" % (key, last))


def unmount_all():
    for where in mounted.values():
        subprocess.run(["umount", where], capture_output=True)
        if os.path.ismount(where):
            subprocess.run(["umount", "-l", where], capture_output=True)
    mounted.clear()


def dir_size(path):
    total = 0
    for base, _, files in os.walk(path):
        for f in files:
            try:
                total += os.path.getsize(os.path.join(base, f))
            except OSError:
                pass
    return total


# ------------------------------------------------------------ trash

def item_path(key):
    return os.path.join(ITEMS_DIR, key + ".json")


def items():
    return [i for i in (load_json(p, None) for p in sorted(glob.glob(os.path.join(ITEMS_DIR, "*.json")))) if i]


def remember(action, name, key, **extra):
    recent = load_json(RECENT, [])
    recent.insert(0, dict(time=now().isoformat(), action=action, name=name, key=key, **extra))
    save_json(RECENT, recent[:KEEP_RECENT], 0o600)


def trash_one(row, live_paths):
    """Deleted record: moves its folder away. True when settled (moved, or
    nothing to move), False to try again at the next run."""
    path = row.get("imagePath") or ""
    name = row.get("imageName") or path
    desc = row.get("imageDesc") or ""
    if desc.startswith("[fogx-"):
        return True                     # request or copy in progress: not a backup
    if not SAFE_NAME.match(path) or path in RESERVED:
        log("record %s deleted: path \"%s\" ignored" % (name, path))
        return True
    if path in live_paths:
        log("record %s deleted: folder %s still used by another record, left alone" % (name, path))
        return True
    if os.path.exists(os.path.join(COPY_STATE_DIR, path + ".json")):
        return True                     # folder of a copy: fogx-copy takes care of it
    root = storage_root(row.get("_host"), row.get("_root"))
    src = os.path.join(root, path)
    if not os.path.isdir(src):
        log("record %s deleted: no folder, nothing to move" % name)
        return True
    if not os.listdir(src):
        log("record %s deleted: empty folder, left in place" % name)
        return True
    trash_root = os.path.join(root, TRASH)
    os.makedirs(trash_root, exist_ok=True)
    os.chmod(trash_root, 0o775)
    key, n = path, 1
    while os.path.exists(os.path.join(trash_root, key)) or os.path.exists(item_path(key)):
        n += 1
        key = "%s~%d" % (path, n)
    size = dir_size(src)
    os.rename(src, os.path.join(trash_root, key))
    deleted = now()
    item = {"key": key, "row": {c: v for c, v in row.items() if not c.startswith("_")},
            "group": row.get("_group"), "host": row.get("_host"), "root": row.get("_root"),
            "size": size, "deleted": deleted.isoformat(),
            "purge_after": (deleted + datetime.timedelta(days=KEEP_DAYS)).isoformat()}
    save_json(item_path(key), item, 0o600)
    remember("trashed", name, key, size=size)
    log("moved to the trash: %s (%.1f GB) -> %s/%s" % (name, size / 1e9, TRASH, key))
    return True


def purge_item(item, why):
    root = storage_root(item.get("host"), item.get("root"))
    where = os.path.join(root, TRASH, item["key"])
    if os.path.isdir(where):
        shutil.rmtree(where)
    os.remove(item_path(item["key"]))
    name = item["row"].get("imageName") or item["key"]
    remember("purged" if why == "request" else "expired", name, item["key"], size=item.get("size", 0))
    log("deleted for good (%s): %s (%.1f GB)" % ("request" if why == "request" else "30 days",
                                               name, item.get("size", 0) / 1e9))


def put_back(item, req_id, columns, live):
    row = item["row"]
    name, path = row.get("imageName") or "", row.get("imagePath") or ""
    for other in live.values():
        if other["imageID"] == str(req_id):
            continue
        if other.get("imageName") == name:
            raise RuntimeError("another backup is already named %s" % name)
        if other.get("imagePath") == path:
            raise RuntimeError("another backup already uses the folder %s" % path)
    root = storage_root(item.get("host"), item.get("root"))
    src, dst = os.path.join(root, TRASH, item["key"]), os.path.join(root, path)
    if not os.path.isdir(src):
        raise RuntimeError("the files of this backup are no longer in the trash")
    if os.path.exists(dst):
        raise RuntimeError("the folder %s already exists: nothing is overwritten" % path)
    os.rename(src, dst)
    sets = ", ".join("`%s` = %s" % (c, value_literal(row.get(c))) for c in columns
                     if c != "imageID" and c in row)
    rows = sql("UPDATE images SET %s WHERE imageID = %d AND imageDesc LIKE '[fogx-untrash] %%'; "
               "SELECT ROW_COUNT()" % (sets, req_id))
    if not rows or rows[-1][0] != "1":
        os.rename(dst, src)             # request withdrawn meanwhile: the backup stays in the trash
        raise RuntimeError("the put back request was withdrawn")
    if item.get("group"):
        sql("UPDATE imageGroupAssoc SET igaStorageGroupID = %d WHERE igaImageID = %d"
            % (int(item["group"]), req_id))
    os.remove(item_path(item["key"]))
    remember("put_back", name, item["key"], image_id=req_id)
    log("put back: %s (record %d)" % (name, req_id))


def handle_requests(live, columns, results):
    for iid, row in sorted(live.items(), key=lambda kv: int(kv[0])):
        desc = row.get("imageDesc") or ""
        kind = "untrash" if desc.startswith(UNTRASH) else "purge" if desc.startswith(PURGE) else None
        if not kind:
            continue
        req_id = int(iid)
        key = desc.split("\n", 1)[0][len(UNTRASH if kind == "untrash" else PURGE):].strip()
        result = {"request": req_id, "kind": kind, "key": key, "time": now().isoformat()}
        try:
            if not SAFE_KEY.match(key) or not os.path.exists(item_path(key)):
                raise RuntimeError("this backup is not in the trash")
            item = load_json(item_path(key), None)
            if not item:
                raise RuntimeError("unreadable trash entry")
            if kind == "purge":
                purge_item(item, "request")
                delete_request(req_id)
            else:
                put_back(item, req_id, columns, live)
                row.update(item["row"])           # the record is now the original one
            result["state"] = "done"
        except (RuntimeError, OSError, subprocess.CalledProcessError) as e:
            log("request %s %s refused: %s" % (kind, key, e))
            result.update(state="failed", message=str(e))
            delete_request(req_id)
        results.insert(0, result)


def expire():
    limit = now()
    for item in items():
        try:
            if datetime.datetime.fromisoformat(item["purge_after"]) <= limit:
                purge_item(item, "expired")
        except (RuntimeError, OSError, KeyError, ValueError) as e:
            log("cannot expire %s: %s" % (item.get("key"), e))


def publish(results):
    data = {
        "service": "fogx-trash", "version": 1, "keep_days": KEEP_DAYS,
        "items": [{
            "key": i["key"], "name": i["row"].get("imageName") or i["key"],
            "path": i["row"].get("imagePath") or "", "description": i["row"].get("imageDesc") or "",
            "created": i["row"].get("imageDateTime") or "", "partition_type": i["row"].get("imagePartitionTypeID") or "",
            "group": i.get("group"), "size": i.get("size", 0),
            "deleted": i["deleted"], "purge_after": i["purge_after"],
        } for i in sorted(items(), key=lambda i: i["deleted"], reverse=True)],
        "recent": load_json(RECENT, []),
        "results": results[:KEEP_RESULTS],
    }
    # Written only when the content changes (checked: time of that change):
    # idle, no disk write
    old = load_json(STATUS, {})
    if {k: v for k, v in old.items() if k != "checked"} == data:
        return
    data["checked"] = now().isoformat()
    save_json(STATUS, data)


def main():
    os.makedirs(os.path.dirname(LOCK), exist_ok=True)
    lock = open(LOCK, "w")
    try:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except BlockingIOError:
        return 0
    os.makedirs(ITEMS_DIR, mode=0o700, exist_ok=True)
    columns = image_columns()
    live = read_images(columns)
    previous = load_json(SNAPSHOT, None)
    pending = load_json(PENDING, [])
    results = load_json(STATUS, {}).get("results", [])
    try:
        # Records gone since the previous run: to be moved to the trash
        if previous is not None:
            for iid, row in previous.items():
                if iid not in live:
                    pending.append(dict(row, _since=time.time()))
        live_paths = {r.get("imagePath") for r in live.values()}
        still = []
        for row in pending:
            try:
                if not trash_one(row, live_paths):
                    still.append(row)
            except (RuntimeError, OSError) as e:
                if time.time() - row.get("_since", time.time()) < PENDING_DAYS * 86400:
                    if not row.get("_logged"):
                        log("record %s deleted: folder not moved yet (%s), will try again"
                            % (row.get("imageName"), e))
                        row["_logged"] = True
                    still.append(row)
                else:
                    log("record %s deleted: given up after %d day(s) (%s)" % (row.get("imageName"), PENDING_DAYS, e))
        save_json(PENDING, still, 0o600)
        handle_requests(live, columns, results)
        expire()
    finally:
        unmount_all()
        # Snapshot taken after the requests: a record put back is known
        # (fixed order: an identical snapshot is not written again)
        save_json(SNAPSHOT, {iid: live[iid] for iid in sorted(live, key=str)
                             if not (live[iid].get("imageDesc") or "").startswith((UNTRASH, PURGE))}, 0o600)
    publish(results)
    return 0


if __name__ == "__main__":
    sys.exit(main())
