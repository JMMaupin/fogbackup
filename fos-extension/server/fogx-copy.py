#!/usr/bin/env python3
"""fogx-copy: copies a FOG backup of another server to this server.

Requested by FogBackup (0.10.0) with this server's access key: FogBackup
creates the image record here (same fields as the original) and puts a
request line at the top of its description:

    [fogx-copy] src=<address>:<NFS export> from=<name of the source server>

followed by the original description. <NFS export> is the master storage of
the source server; the folder copied is <export>/<image path>, the path of
the record created here being the same. FogBackup only needs the rights its
role already has (image.create, image.delete, storagegroup.view).

Run every 15 s (fogx-copy.timer), as root. One copy at a time, oldest
request first:
  1. mounts the source read-only (NFS) and this server's master storage
     (read from FOG's database), under /run/fogx-copy;
  2. refuses a folder already here that does not come from an interrupted
     copy (nothing is ever overwritten), and a storage too full;
  3. copies file by file: SHA-256 of the source while reading, written to
     ".<name>.part", then the copy is read back (cache dropped) and the
     fingerprints compared before it is renamed;
  4. end: size on the server, request line replaced by
     "Copied from <source> on <date>."; the backup can be restored.

Failure: the line becomes "[fogx-copy-failed] ...". Retry (FogBackup): the
record is deleted then requested again; the state of the copy, kept per image
folder, keeps the files already verified.
Cancellation (FogBackup deletes the record): a copy in progress stops within
20 s; the folder IT created (never another one) is removed, at once for a
copy in progress, after a minute without a record for a failed copy (a retry
deletes then creates the record again in less than a second).

Progress for FogBackup: /var/www/html/fogx-status/copy-<id>.json
(kind copy, state running/done/failed/cancelled, step, percent, message);
copy-service.json tells that fogx-copy is installed.
Log: /var/log/fogx-copy.log. State of the copies: /var/lib/fogx/copy/.
"""

import datetime
import fcntl
import glob
import hashlib
import ipaddress
import json
import os
import re
import shutil
import socket
import subprocess
import sys
import queue
import tempfile
import threading
import time

STATUS_DIR = "/var/www/html/fogx-status"
STATE_DIR = "/var/lib/fogx/copy"
MOUNT_DIR = "/run/fogx-copy"
LOCK = "/run/lock/fogx-copy.lock"
LOG = "/var/log/fogx-copy.log"
MARK = "[fogx-copy] "
FAILED = "[fogx-copy-failed] "
CHUNK = 8 * 1024 * 1024
READ_AHEAD = 8                  # blocks read ahead (64 MB) while writing
MARGIN = 2 * 1024 ** 3          # free space kept on the storage
ORPHAN_SECONDS = 60             # failed copy without a record for 1 min: discarded
KEEP_STATUS_DAYS = 7
SAFE_EXPORT = re.compile(r"^/[A-Za-z0-9._/-]*$")
SAFE_NAME = re.compile(r"^[A-Za-z0-9._-]+$")
RESERVED = {"dev", "postdownloadscripts", ".", ".."}


class Cancelled(Exception):
    pass


# Error messages (RuntimeError) are shown as they are by FogBackup
# ("Copy failed: ...").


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


def pending_job():
    rows = sql("SELECT imageID, HEX(imagePath), HEX(imageDesc) FROM images "
               "WHERE imageDesc LIKE '[fogx-copy] %' ORDER BY imageID LIMIT 1")
    if not rows:
        return None
    iid, path, desc = rows[0]
    return int(iid), bytes.fromhex(path).decode("utf-8"), bytes.fromhex(desc).decode("utf-8")


def current_desc(image_id):
    rows = sql("SELECT HEX(imageDesc) FROM images WHERE imageID = %d" % image_id)
    return bytes.fromhex(rows[0][0]).decode("utf-8") if rows else None


def path_in_use(path):
    return bool(sql("SELECT 1 FROM images WHERE imagePath = %s LIMIT 1" % text_literal(path)))


def set_desc(image_id, desc, server_size=None):
    """Replaces the description of a request still in place; False if it is gone."""
    extra = "" if server_size is None else ", imageServerSize = %d" % server_size
    rows = sql("UPDATE images SET imageDesc = %s%s WHERE imageID = %d AND imageDesc LIKE '[fogx-copy] %%'; "
               "SELECT ROW_COUNT()" % (text_literal(desc), extra, image_id))
    return bool(rows) and rows[-1][0] == "1"


def own_addresses():
    addrs = {"127.0.0.1", "localhost", socket.gethostname()}
    try:
        out = subprocess.run(["hostname", "-I"], capture_output=True, text=True).stdout
        addrs.update(out.split())
    except OSError:
        pass
    return addrs


def target_storage(image_id):
    """(host, root folder) of the master node of the image's storage group."""
    rows = sql("SELECT m.ngmHostname, m.ngmRootPath FROM nfsGroupMembers m "
               "JOIN imageGroupAssoc a ON a.igaStorageGroupID = m.ngmGroupID "
               "WHERE a.igaImageID = %d AND m.ngmIsMasterNode = '1' AND m.ngmIsEnabled = '1' "
               "ORDER BY a.igaPrimary DESC LIMIT 1" % image_id)
    if not rows:
        raise RuntimeError("this image has no active master storage node on this server")
    return rows[0][0], rows[0][1]


# ------------------------------------------------------------ request

def parse_request(first_line):
    """"[fogx-copy] src=ip:/export from=Name" -> (ip, export, name)."""
    m = re.match(r"^\[fogx-copy\] src=(\S+) from=(.*)$", first_line.strip())
    if not m:
        raise RuntimeError("unreadable copy request")
    src, source_name = m.group(1), m.group(2).strip() or "another server"
    host, sep, export = src.partition(":")
    if not sep:
        raise RuntimeError("source without a folder: %s" % src)
    ip = ipaddress.ip_address(host)            # ValueError if it is not an address
    if not ip.is_private:
        raise RuntimeError("source outside the local network: %s" % host)
    if not SAFE_EXPORT.match(export) or ".." in export.split("/"):
        raise RuntimeError("source folder refused: %s" % export)
    return str(ip), export.rstrip("/") or "/", source_name


# ------------------------------------------------------------ mounts

def mount_nfs(remote, where, read_only):
    os.makedirs(where, exist_ok=True)
    if os.path.ismount(where):
        subprocess.run(["umount", where], capture_output=True)
    base = "ro,soft,timeo=600,retrans=3" if read_only else "rw,hard"
    last = ""
    # NFS v3 first (what NAS storages commonly export), otherwise the default version
    for opts in (base + ",vers=3", base):
        r = subprocess.run(["mount", "-t", "nfs", "-o", opts, remote, where], capture_output=True, text=True)
        if r.returncode == 0:
            return
        last = (r.stderr or r.stdout).strip()
    raise RuntimeError("cannot mount %s: %s" % (remote, last))


def storage_root(host, root):
    """Root folder of this server's storage: local, or mounted over NFS."""
    if host in own_addresses():
        return root
    where = os.path.join(MOUNT_DIR, "dst")
    mount_nfs("%s:%s" % (host, root), where, read_only=False)
    return where


def unmount_all():
    for where in (os.path.join(MOUNT_DIR, "src"), os.path.join(MOUNT_DIR, "dst")):
        if os.path.ismount(where):
            subprocess.run(["umount", where], capture_output=True)
            if os.path.ismount(where):
                subprocess.run(["umount", "-l", where], capture_output=True)


# ------------------------------------------------------------ copy

def state_path(image_path):
    return os.path.join(STATE_DIR, image_path + ".json")


def status_path(image_id):
    return os.path.join(STATUS_DIR, "copy-%d.json" % image_id)


class Job:
    def __init__(self, image_id, path, desc):
        self.id = image_id
        self.path = path
        self.lines = desc.split("\n", 1)
        self.original = self.lines[1] if len(self.lines) > 1 else ""
        self.status_file = status_path(image_id)
        self.state_file = state_path(path)
        self.status = {"kind": "copy", "image": path, "id": image_id, "state": "running",
                       "step": "Starting", "percent": 0, "message": "", "from": "",
                       "started": now().isoformat(), "bytes_total": 0, "bytes_done": 0}
        old = load_json(self.status_file, {})
        if old.get("state") == "running" and old.get("started"):
            self.status["started"] = old["started"]   # resumed after a restart of the server
        self.dst = None              # folder of the copy, once known
        self.last_publish = 0.0
        self.last_check = time.monotonic()
        self.t0 = time.monotonic()
        self.done0 = 0

    def publish(self, force=False, **kv):
        self.status.update(kv)
        t = time.monotonic()
        if not force and t - self.last_publish < 2:
            return
        self.last_publish = t
        self.status["updated"] = now().isoformat()
        save_json(self.status_file, self.status)

    def check_still_wanted(self):
        """Record deleted in FogBackup (or request removed): stop."""
        t = time.monotonic()
        if t - self.last_check < 20:
            return
        self.last_check = t
        d = current_desc(self.id)
        if d is None or not d.startswith(MARK):
            raise Cancelled()

    def eta(self, done, total):
        rate = (done - self.done0) / max(1.0, time.monotonic() - self.t0)
        return int((total - done) / rate) if rate > 0 else None


def chunks(path, fadvise=False):
    """Blocks of a file, read ahead by a separate thread: reading (source or
    read-back) happens while the previous block is written or hashed. Reading
    then writing in turn added both times up (34 MB/s measured on a copy
    between two servers of a gigabit LAN)."""
    q = queue.Queue(READ_AHEAD)
    stop = threading.Event()

    def reader():
        try:
            with open(path, "rb") as f:
                if fadvise:
                    try:
                        os.posix_fadvise(f.fileno(), 0, 0, os.POSIX_FADV_DONTNEED)
                    except OSError:
                        pass
                while not stop.is_set():
                    b = f.read(CHUNK)
                    q.put(b)
                    if not b:
                        return
        except BaseException as e:     # passed to the main thread
            q.put(e)

    t = threading.Thread(target=reader, daemon=True)
    t.start()
    try:
        while True:
            b = q.get()
            if isinstance(b, BaseException):
                raise b
            if not b:
                return
            yield b
    finally:
        stop.set()
        while t.is_alive():            # unblocks a reader waiting for room
            try:
                q.get(timeout=0.2)
            except queue.Empty:
                pass


def sha256_file(path, job, label, base, total):
    """Reads a whole file back, cache dropped first (read from the storage)."""
    h = hashlib.sha256()
    n = 0
    for b in chunks(path, fadvise=True):
        h.update(b)
        n += len(b)
        job.check_still_wanted()
        job.publish(step=label, percent=int(100 * (base + n) / max(1, 2 * total)),
                    bytes_done=(base + n) // 2, eta=job.eta(base + n, 2 * total))
    return h.hexdigest()


def run(job):
    ip, export, source_name = parse_request(job.lines[0])
    job.status["from"] = source_name
    if not SAFE_NAME.match(job.path) or job.path in RESERVED:
        raise RuntimeError("image path refused: %s" % job.path)

    host, root = target_storage(job.id)
    job.publish(force=True, step="Connecting to this server's storage")
    dst = os.path.join(storage_root(host, root), job.path)
    job.dst = dst
    job.publish(force=True, step="Connecting to %s" % source_name)
    src_root = os.path.join(MOUNT_DIR, "src")
    mount_nfs("%s:%s" % (ip, export), src_root, read_only=True)
    src = os.path.join(src_root, job.path)

    if not os.path.isdir(src):
        raise RuntimeError("backup not found on %s: %s/%s" % (source_name, export, job.path))
    files = sorted(os.listdir(src))
    for name in files:
        if not os.path.isfile(os.path.join(src, name)):
            raise RuntimeError("unexpected sub-folder in the backup: %s" % name)
    if not files:
        raise RuntimeError("empty backup on %s" % source_name)

    state = load_json(job.state_file, None)
    if os.path.exists(dst) and not (state and state.get("created_dir")):
        raise RuntimeError("folder %s already exists on this server: nothing is overwritten" % job.path)
    if state is None:
        state = {"image": job.path, "created_dir": False, "files": {}}
    state.update(id=job.id, src="%s:%s" % (ip, export), dst_host=host, dst_root=root, orphan_since=None)
    if not os.path.exists(dst):
        os.mkdir(dst)
        os.chmod(dst, 0o775)
        state["created_dir"] = True
    save_json(job.state_file, state, 0o600)

    sizes = {n: os.path.getsize(os.path.join(src, n)) for n in files}
    total = sum(sizes.values())
    done = {n for n in state["files"]
            if n in sizes and os.path.isfile(os.path.join(dst, n)) and os.path.getsize(os.path.join(dst, n)) == sizes[n]}
    remaining = sum(sizes[n] for n in files if n not in done)
    free = shutil.disk_usage(dst).free
    if free < remaining + MARGIN:
        raise RuntimeError("not enough space on this server: %.1f GB free, %.1f GB to copy"
                           % (free / 1e9, remaining / 1e9))

    # base: bytes read + read back so far (each byte counts twice)
    base = 2 * sum(sizes[n] for n in done)
    job.done0 = base
    job.status["bytes_total"] = total
    log("copy of %s (image %d) from %s (%s:%s), %d files, %.1f GB%s"
        % (job.path, job.id, source_name, ip, export, len(files), total / 1e9,
           ", resumed (%d files already verified)" % len(done) if done else ""))
    for k, name in enumerate(files, 1):
        if name in done:
            continue
        s_path, final, part = os.path.join(src, name), os.path.join(dst, name), os.path.join(dst, "." + name + ".part")
        label = "%s (%d/%d)" % (name, k, len(files))
        h = hashlib.sha256()
        n = 0
        with open(part, "wb") as fo:
            for b in chunks(s_path):
                h.update(b)
                fo.write(b)
                n += len(b)
                job.check_still_wanted()
                job.publish(step="Copying " + label, percent=int(100 * (base + n) / max(1, 2 * total)),
                            bytes_done=(base + n) // 2, eta=job.eta(base + n, 2 * total))
            fo.flush()
            os.fsync(fo.fileno())
        if n != sizes[name]:
            raise RuntimeError("%s changed size during the copy" % name)
        base += n
        digest = sha256_file(part, job, "Checking " + label, base, total)
        if digest != h.hexdigest():
            os.remove(part)
            raise RuntimeError("%s: the copy read back differs from the original (file removed)" % name)
        base += n
        os.chmod(part, os.stat(s_path).st_mode & 0o777)
        os.replace(part, final)
        state["files"][name] = digest
        save_json(job.state_file, state, 0o600)

    # End: the record becomes an ordinary backup, if it is still there
    # (deleted between two checks: cancellation, the folder is removed)
    note = "Copied from %s on %s." % (source_name, now().strftime("%Y-%m-%d"))
    if not set_desc(job.id, note + (" " + job.original if job.original else ""), server_size=total):
        raise Cancelled()
    os.remove(job.state_file)
    minutes = max(1, round((time.monotonic() - job.t0) / 60))
    job.publish(force=True, state="done", step="Copied and checked", percent=100, bytes_done=total, eta=0,
                message="%d files, %.1f GB, checked (SHA-256), %d min" % (len(files), total / 1e9, minutes))
    log("copy finished: %s (image %d), %.1f GB verified in %d min" % (job.path, job.id, total / 1e9, minutes))


def remove_copy(state, where):
    """Removes the folder of a copy, only if that copy created it."""
    if state.get("created_dir") and where and os.path.isdir(where):
        shutil.rmtree(where, ignore_errors=True)
        return ", folder removed"
    return ""


def cancel(job):
    """Record deleted during the copy: removes the folder created by this copy."""
    state = load_json(job.state_file, {})
    removed = remove_copy(state, job.dst)
    try:
        os.remove(job.state_file)
    except OSError:
        pass
    job.publish(force=True, state="cancelled", step="Cancelled", message="Copy cancelled in FogBackup")
    log("copy cancelled: %s (image %d)%s" % (job.path, job.id, removed))


def fail(job, reason):
    d = current_desc(job.id)
    if d is not None and d.startswith(MARK):
        set_desc(job.id, FAILED + d[len(MARK):])
    job.publish(force=True, state="failed", step="Failed", message=str(reason))
    log("copy of %s (image %d) failed: %s" % (job.path, job.id, reason))


def sweep_orphans():
    """Failed copies whose record was deleted (Discard in FogBackup)."""
    for p in glob.glob(os.path.join(STATE_DIR, "*.json")):
        state = load_json(p, None)
        path = (state or {}).get("image", "")
        if not state or not SAFE_NAME.match(path) or path in RESERVED:
            continue
        if path_in_use(path):
            if state.get("orphan_since"):
                state["orphan_since"] = None
                save_json(p, state, 0o600)
            continue
        if not state.get("orphan_since"):
            state["orphan_since"] = time.time()
            save_json(p, state, 0o600)
            continue
        if time.time() - state["orphan_since"] < ORPHAN_SECONDS:
            continue
        removed = ""
        try:
            if state.get("dst_host") and state.get("dst_root"):
                removed = remove_copy(state, os.path.join(storage_root(state["dst_host"], state["dst_root"]), path))
        except (RuntimeError, OSError) as e:
            log("copy discarded %s: folder not removed (%s)" % (path, e))
        finally:
            unmount_all()
        os.remove(p)
        if state.get("id"):
            st = load_json(status_path(state["id"]), {})
            if st:
                st.update(state="cancelled", step="Cancelled", message="Copy discarded in FogBackup",
                          updated=now().isoformat())
                save_json(status_path(state["id"]), st)
        log("copy discarded: %s%s" % (path, removed))


def heartbeat():
    """Presence for FogBackup (copy-service.json): fogx-copy is installed here.
    FogBackup only checks that the file exists: written once, never refreshed
    (idle, no disk write)."""
    save_json(os.path.join(STATUS_DIR, "copy-service.json"), {"service": "fogx-copy", "version": 1})


def tidy_status():
    """Progress files of the copies finished more than a week ago."""
    limit = time.time() - KEEP_STATUS_DAYS * 86400
    for p in glob.glob(os.path.join(STATUS_DIR, "copy-[0-9]*.json")):
        s = load_json(p, {})
        if s.get("state") != "running" and os.path.getmtime(p) < limit:
            os.remove(p)


def main():
    os.makedirs(os.path.dirname(LOCK), exist_ok=True)
    lock = open(LOCK, "w")
    try:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except BlockingIOError:
        return 0
    heartbeat()
    tidy_status()
    sweep_orphans()
    job_row = pending_job()
    if job_row is None:
        return 0
    job = Job(*job_row)
    try:
        run(job)
    except Cancelled:
        cancel(job)
    except (RuntimeError, OSError, ValueError, subprocess.CalledProcessError) as e:
        fail(job, e)
    finally:
        unmount_all()
    return 0


if __name__ == "__main__":
    sys.exit(main())
