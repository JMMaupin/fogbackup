#!/usr/bin/env python3
"""fogx-proxy-check: which servers answer network boot on this LAN.

Sends one network boot request (DHCPDISCOVER of a 64-bit UEFI PC) for a
made-up network card, then lists the replies received within 3 seconds:

- proxies: servers that offer network boot (option 60 "PXEClient") to this
  unknown card. When several FOG servers share a LAN, every one of them must
  filter (PXE_FILTER=tasks): a server that answers an unknown card answers
  every PC, in a race with the right server. "self" marks this server.
- dhcp_servers: servers that offer an address. More than one is a problem of
  its own (two DHCP servers on the LAN).

The card is 02:66:6f:67:78:78 ("fogx", locally administered: no real PC has
it); fogx-pxe-sync never reports it as an unknown PC.

Result in /run/fogx-status/proxies.json (RAM: redone every hour, it must not
wake the disk), published through the symlink
/var/www/html/fogx-status/proxies.json; summary on stdout. Run every
hour (fogx-proxy-check.timer) and by install.sh. Needs root (UDP port 68).
"""

import datetime
import json
import os
import re
import socket
import struct
import subprocess
import sys
import time

PROXY_CONF = "/etc/dnsmasq.d/fog-proxy.conf"
STATUS = "/run/fogx-status/proxies.json"            # RAM (tmpfs)
PUBLISHED = "/var/www/html/fogx-status/proxies.json"  # symlink to STATUS
PROBE_MAC = bytes.fromhex("02666f677878")
WAIT_SECONDS = 3.0
MAGIC = b"\x63\x82\x53\x63"


def lan_interface():
    """Interface of the proxy DHCP (interface= in fog-proxy.conf), or None."""
    try:
        with open(PROXY_CONF, encoding="utf-8") as f:
            for line in f:
                m = re.match(r"\s*interface=(\S+)", line)
                if m:
                    return m.group(1)
    except OSError:
        pass
    return None


def own_addresses():
    out = subprocess.run(["ip", "-o", "-4", "addr", "show"], capture_output=True, text=True).stdout
    return {m.group(1) for m in re.finditer(r"inet (\d+\.\d+\.\d+\.\d+)/", out)}


def discover_packet(xid):
    # op, htype, hlen, hops, xid, secs, flags (broadcast), ciaddr, yiaddr,
    # siaddr, giaddr, chaddr, sname, file
    header = struct.pack("!BBBBIHH4s4s4s4s16s64s128s", 1, 1, 6, 0, xid, 0, 0x8000,
                         bytes(4), bytes(4), bytes(4), bytes(4), PROBE_MAC + bytes(10), b"", b"")
    vendor = b"PXEClient:Arch:00007:UNDI:003016"
    requested = [1, 3, 6, 43, 54, 60, 66, 67, 97, 128, 129, 130]
    opts = bytes([53, 1, 1])                                # DHCPDISCOVER
    opts += bytes([60, len(vendor)]) + vendor               # vendor class
    opts += bytes([93, 2, 0, 7])                            # architecture: x64 UEFI
    opts += bytes([94, 3, 1, 3, 16])                        # UNDI 3.16
    opts += bytes([97, 17, 0]) + b"fogx-proxy-check"        # machine id (16 bytes)
    opts += bytes([55, len(requested)] + requested)
    return header + MAGIC + opts + b"\xff"


def parse(data):
    if len(data) < 240 or data[236:240] != MAGIC or data[0] != 2:
        return None
    opts, i = {}, 240
    while i < len(data):
        code = data[i]
        if code == 255:
            break
        if code == 0:
            i += 1
            continue
        if i + 1 >= len(data):
            break
        n = data[i + 1]
        opts.setdefault(code, data[i + 2:i + 2 + n])
        i += 2 + n
    return {
        "xid": struct.unpack("!I", data[4:8])[0],
        "yiaddr": socket.inet_ntoa(data[16:20]),
        "siaddr": socket.inet_ntoa(data[20:24]),
        "file": data[108:236].split(b"\0")[0].decode("ascii", "replace"),
        "opts": opts,
    }


def check():
    iface = lan_interface()
    mine = own_addresses()
    xid = int.from_bytes(os.urandom(4), "big")
    proxies, dhcp = {}, {}
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM, socket.IPPROTO_UDP)
    try:
        s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        s.setsockopt(socket.SOL_SOCKET, socket.SO_BROADCAST, 1)
        if iface:
            s.setsockopt(socket.SOL_SOCKET, socket.SO_BINDTODEVICE, iface.encode() + b"\0")
        s.bind(("", 68))
        s.sendto(discover_packet(xid), ("255.255.255.255", 67))
        end = time.monotonic() + WAIT_SECONDS
        while (left := end - time.monotonic()) > 0:
            s.settimeout(left)
            try:
                data, (src, _) = s.recvfrom(4096)
            except socket.timeout:
                break
            reply = parse(data)
            if not reply or reply["xid"] != xid:
                continue
            o = reply["opts"]
            server = socket.inet_ntoa(o[54]) if len(o.get(54, b"")) == 4 else src
            if o.get(60, b"").startswith(b"PXEClient"):
                boot = reply["file"] or o.get(67, b"").split(b"\0")[0].decode("ascii", "replace")
                if not boot and 43 in o:
                    boot = "(PXE menu)"   # proxy DHCP: the file comes in a later exchange
                proxies[server] = {
                    "server": server,
                    "self": server in mine,
                    "boot_file": boot,
                    "offers_address": reply["yiaddr"] != "0.0.0.0",
                }
            elif reply["yiaddr"] != "0.0.0.0":
                dhcp[server] = {"server": server, "offered": reply["yiaddr"]}
    finally:
        s.close()
    return iface, list(proxies.values()), list(dhcp.values())


def publish_link():
    """Point the published path at the file in RAM, once (on the first run
    it replaces the former file on disk)."""
    if os.path.islink(PUBLISHED) and os.readlink(PUBLISHED) == STATUS:
        return
    os.makedirs(os.path.dirname(PUBLISHED), exist_ok=True)
    tmp = f"{PUBLISHED}.tmp.{os.getpid()}"
    os.symlink(STATUS, tmp)
    os.replace(tmp, PUBLISHED)


def main():
    result = {
        "checked": datetime.datetime.now().astimezone().isoformat(timespec="seconds"),
        "probe_mac": PROBE_MAC.hex(":"),
        "interface": None, "proxies": [], "dhcp_servers": [], "error": None,
    }
    try:
        result["interface"], result["proxies"], result["dhcp_servers"] = check()
    except OSError as e:
        result["error"] = str(e)
    os.makedirs(os.path.dirname(STATUS), exist_ok=True)
    tmp = f"{STATUS}.tmp.{os.getpid()}"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(result, f)
        f.write("\n")
    os.chmod(tmp, 0o644)
    os.replace(tmp, STATUS)
    publish_link()

    if result["error"]:
        print(f"fogx-proxy-check: {result['error']}", file=sys.stderr)
        return 1
    others = [p for p in result["proxies"] if not p["self"]]
    for p in result["proxies"]:
        who = "this server" if p["self"] else "ANOTHER server"
        boot = f", boot file {p['boot_file']}" if p["boot_file"] else ""
        print(f"network boot offered to an unknown PC by {p['server']} ({who}){boot}")
    if not result["proxies"]:
        print("no server offers network boot to an unknown PC")
    for d in result["dhcp_servers"]:
        print(f"DHCP server {d['server']} (offered {d['offered']})")
    if len(result["dhcp_servers"]) > 1:
        print("several DHCP servers answer on this LAN")
    return 2 if others else 0


if __name__ == "__main__":
    sys.exit(main())
