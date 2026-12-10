#!/usr/bin/env python3
"""Generates the diagrams of the documentation: docs/architecture.svg and
docs/img/*.svg.

Visual language: grey = FOG as installed,
blue = what fogx adds, green = FogBackup, yellow = hardware / firmware.

    python docs/diagrams/make_diagrams.py

After a change, render each SVG to an image and check that no text overlaps
another (for example: msedge --headless=new --screenshot=out.png file:///...).
"""
import os
from html import escape

OUT = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'img'))

STYLE = """
      .zone { fill: #f8fafc; stroke: #94a3b8; stroke-width: 1.5; stroke-dasharray: 6 4; }
      .zt { font-size: 16px; font-weight: 700; fill: #0f172a; }
      .native { fill: #eef0f3; stroke: #9aa3ae; stroke-width: 1.2; }
      .fogx { fill: #e0ecff; stroke: #3b6fd8; stroke-width: 1.4; }
      .app { fill: #dcf5e3; stroke: #2f9e5b; stroke-width: 1.4; }
      .hw { fill: #fff7e0; stroke: #c99a2e; stroke-width: 1.2; }
      .warn { fill: #fdecec; stroke: #d14343; stroke-width: 1.4; }
      .white { fill: #ffffff; stroke: #94a3b8; stroke-width: 1.2; }
      .empty { fill: #ffffff; stroke: #64748b; stroke-width: 1.2; stroke-dasharray: 5 3; }
      .bt { font-size: 14px; font-weight: 700; fill: #0f172a; }
      .t { fill: #1e293b; font-size: 13px; }
      .s { fill: #475569; font-size: 12px; }
      .xs { fill: #475569; font-size: 11px; }
      .mono { font-family: Consolas, 'Courier New', monospace; font-size: 12px; }
      .line { stroke: #334155; stroke-width: 1.6; fill: none; marker-end: url(#arrow); }
      .plain { stroke: #334155; stroke-width: 1.6; fill: none; }
      .thin { stroke: #94a3b8; stroke-width: 1.2; fill: none; stroke-dasharray: 5 4; }
      .num { fill: #0f172a; }
      .numt { fill: #ffffff; font-size: 12px; font-weight: 700; text-anchor: middle; }
      .halo { paint-order: stroke; stroke: #ffffff; stroke-width: 5px; stroke-linejoin: round; }
"""


class Diagram:
    def __init__(self, w, h, title, subtitle=None):
        self.w, self.h = w, h
        self.p = [f'<rect width="{w}" height="{h}" fill="#ffffff"/>']
        self.text(30, 34, title, size=22, weight=700, fill='#0f172a')
        if subtitle:
            self.text(30, 56, subtitle, cls='s')

    def text(self, x, y, t, cls='t', size=None, weight=None, anchor=None, fill=None, extra=''):
        a = [f'x="{x}"', f'y="{y}"', f'class="{cls}"']
        # inline style: a presentation attribute would lose against the CSS class
        st = []
        if size: st.append(f'font-size:{size}px')
        if weight: st.append(f'font-weight:{weight}')
        if fill: st.append(f'fill:{fill}')
        if st: a.append(f'style="{";".join(st)}"')
        if anchor: a.append(f'text-anchor="{anchor}"')
        if extra: a.append(extra)
        self.p.append(f'<text {" ".join(a)}>{escape(t)}</text>')

    def rect(self, x, y, w, h, cls='white', rx=8, extra=''):
        self.p.append(f'<rect x="{x}" y="{y}" width="{w}" height="{h}" rx="{rx}" class="{cls}" {extra}/>')

    def raw(self, s):
        self.p.append(s)

    def box(self, x, y, w, h, cls, title=None, lines=(), sub=None, line_h=18, top=22):
        """Rounded box: bold title, optional grey subtitle, then lines."""
        self.rect(x, y, w, h, cls)
        cy = y + top
        if title:
            self.text(x + 14, cy, title, cls='bt')
            cy += 19 if sub else line_h + 2
        if sub:
            self.text(x + 14, cy, sub, cls='s')
            cy += line_h + 2
        for ln in lines:
            if isinstance(ln, tuple):
                self.text(x + 14, cy, ln[0], cls=ln[1])
            else:
                self.text(x + 14, cy, ln)
            cy += line_h

    def arrow(self, d, cls='line'):
        self.p.append(f'<path d="{d}" class="{cls}"/>')

    def num(self, x, y, n, r=11, fill='#0f172a'):
        self.p.append(f'<circle cx="{x}" cy="{y}" r="{r}" fill="{fill}"/>')
        self.p.append(f'<text x="{x}" y="{y + 4}" class="numt">{escape(str(n))}</text>')

    def check(self, x, y, on=True):
        """Small checkbox, top-left at (x, y), 12 px."""
        self.p.append(f'<rect x="{x}" y="{y}" width="12" height="12" rx="2" fill="#ffffff" stroke="#475569" stroke-width="1.1"/>')
        if on:
            self.p.append(f'<path d="M{x + 2.5},{y + 6.5} L{x + 5},{y + 9} L{x + 10},{y + 3}" stroke="#2f9e5b" stroke-width="2" fill="none"/>')

    def save(self, name):
        self.save_to(os.path.join(OUT, name))

    def save_to(self, path):
        os.makedirs(os.path.dirname(path), exist_ok=True)
        svg = (f'<svg xmlns="http://www.w3.org/2000/svg" width="{self.w}" height="{self.h}" '
               f'viewBox="0 0 {self.w} {self.h}" font-family="Segoe UI, Arial, sans-serif" font-size="13">\n'
               '  <defs>\n'
               '    <marker id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">\n'
               '      <path d="M0,0 L10,5 L0,10 z" fill="#334155"/>\n'
               '    </marker>\n'
               '    <pattern id="hatch" width="8" height="8" patternUnits="userSpaceOnUse" patternTransform="rotate(45)">\n'
               '      <rect width="8" height="8" fill="#eef0f3"/><line x1="0" y1="0" x2="0" y2="8" stroke="#c3c9d1" stroke-width="3"/>\n'
               '    </pattern>\n'
               f'    <style>{STYLE}    </style>\n'
               '  </defs>\n  ' + '\n  '.join(self.p) + '\n</svg>\n')
        with open(path, 'w', encoding='utf-8', newline='\n') as f:
            f.write(svg)
        print('written', os.path.relpath(path, os.path.join(OUT, '..')))


# ---------------------------------------------------------------- 0. overall architecture
def architecture():
    """docs/architecture.svg: what runs where, FOG unchanged (grey) vs fogx (blue)."""
    H = 1080
    d = Diagram(1400, H, 'FogBackup and fogx: overall architecture',
                'Grey: FOG 1.6.1 as installed (docs.fogproject.org). Blue: what fogx adds. Green: the FogBackup application. '
                'Yellow: hardware. Numbers: one backup, step by step.')
    # zones
    d.rect(30, 78, 420, 742, 'zone', rx=12); d.text(48, 106, 'Windows PC (UEFI, wired Ethernet)', cls='zt')
    d.rect(490, 78, 470, 742, 'zone', rx=12); d.text(508, 106, 'FOG server (Debian 13 VM), one per site', cls='zt')
    d.rect(1000, 78, 370, 292, 'zone', rx=12); d.text(1018, 106, 'Image storage', cls='zt')
    d.rect(1000, 392, 370, 128, 'zone', rx=12); d.text(1018, 420, 'Another FOG server (optional)', cls='zt')
    d.rect(1000, 542, 370, 118, 'zone', rx=12); d.text(1018, 570, 'Notifications (optional)', cls='zt')
    d.rect(1000, 682, 370, 138, 'zone', rx=12); d.text(1018, 710, 'Legend', cls='zt')

    # --- Windows PC
    d.box(48, 120, 384, 196, 'app', 'FogBackup.exe', [
        '• checks that the PC is ready (UEFI, BitLocker, cable…)',
        '• prepares FOG through its REST API (HTTPS)',
        '• sets a one-time network boot, then restarts',
        '• follows the tasks live, on every server',
        '• backups of every server: copy, trash, Activity',
        '• Secure Boot: has the PC trust FOG once per server',
    ], sub='installed in Program Files, updates itself from the server')
    d.box(48, 342, 384, 62, 'hw', 'UEFI firmware', ['network boot (PXE IPv4) once, Secure Boot optional'])
    d.box(48, 432, 384, 186, 'fogx', 'FOS + fogx (in memory, during the task)', [
        '• fogx.sh replaces 8 FOS functions:',
        '\u00a0\u00a0\u00a0picks the Windows disk (fogx_disk)',
        '• copies only Windows, EFI, MSR and Recovery',
        '• rebuilds the partition table on a new disk',
        '• stops without writing if the disk does not match',
        '• data partitions: only on explicit request',
    ], sub="FOS: FOG's small Linux, loaded from the network (native)")
    d.box(48, 646, 384, 62, 'hw', 'Disk of the PC', ['EFI · MSR · C: Windows · Recovery · D: data (left alone)'])
    d.text(48, 744, 'FogBackup never writes to the storage and never', cls='s')
    d.text(48, 762, 'touches a disk itself: FOS does, Windows shut down.', cls='s')
    d.arrow('M240,316 L240,340'); d.num(258, 328, 2)
    d.arrow('M240,404 L240,430')
    d.arrow('M240,618 L240,644')

    # --- FOG server: FOG unchanged
    d.box(508, 120, 434, 182, 'native', 'FOG 1.6.1 (native, no program file changed)', [
        '• web interface and REST API (Bearer token)',
        '• MySQL database: hosts, images, tasks',
        '• TFTP, iPXE, FOS kernel and init',
        '• storage node: images over NFS',
        '• Secure Boot chain: Microsoft-signed shim,',
        "\u00a0\u00a0\u00a0signed iPXE, FOS signed with this server's key",
    ])
    # --- FOG server: fogx tools
    y0 = 322
    d.rect(508, y0, 434, 480, 'fogx')
    d.text(522, y0 + 24, 'fogx server tools (install.sh)', cls='bt')
    tools = [
        ('proxy DHCP (dnsmasq) + PXE filter', 'answers only the PCs with a task here; boot file per profile'),
        ('fogx-pxe-sync (every 10 s)', 'list of PCs answered, profiles → pxe.json, unknown.json'),
        ('fogx-clear-wipe (every minute)', 'removes one-shot host arguments once a task is over'),
        ('fogx-events (every 15 s)', 'task and copy events → events.json (Activity, notifications)'),
        ('fogx-copy (every 15 s)', 'pulls a backup from another server: read-only NFS, SHA-256'),
        ('fogx-trash (every 15 s)', 'deleted backup → .fogx-trash/ for 30 days; Put back'),
        ('fogx-proxy-check (every hour)', 'other network boot servers on the LAN → proxies.json'),
        ('fogx-shrink (on demand)', 'reduced copy of an image, for a smaller disk'),
        ('fogx-fingerprint', "SHA-256 of this server's root authority (Get from server)"),
    ]
    for i, (t, sub_) in enumerate(tools):
        yy = y0 + 50 + i * 42
        d.text(522, yy, t, cls='t')
        d.text(540, yy + 18, sub_, cls='xs')
    d.text(522, y0 + 438, '/fogx-status/*.json  state files read by FogBackup', cls='t')
    d.text(522, y0 + 458, '/fogbackup/  FogBackup.exe, version.json, Get-FogBackup.bat', cls='t')

    # arrows PC <-> FOG
    d.arrow('M432,170 L506,170'); d.num(469, 158, 1)
    d.text(469, 190, 'HTTPS', cls='xs', anchor='middle')
    d.arrow('M508,250 L434,250'); d.num(469, 238, 5)
    d.text(469, 270, 'state', cls='xs', anchor='middle')
    d.arrow('M432,372 L506,380'); d.num(469, 364, 3)
    d.text(469, 400, 'DHCP/PXE', cls='xs', anchor='middle')

    # --- storage
    d.rect(1018, 120, 334, 234, 'native')
    d.text(1032, 144, 'local disk or NAS share (NFS)', cls='bt')
    d.text(1032, 166, 'one folder per backup:', cls='t')
    for i, ln in enumerate(['pc-os-2026-12-07-1830   Windows + boot', 'pc-osdata-…   with a data partition (rare)',
                            'pc-os-…-small   reduced copy']):
        d.text(1046, 186 + i * 18, ln, cls='s')
    d.rect(1032, 246, 306, 44, 'fogx', rx=6)
    d.text(1044, 266, 'dev/postinitscripts/', cls='t')
    d.text(1044, 283, 'fog.postinit loads fogx.sh into FOS', cls='xs')
    d.rect(1032, 298, 306, 44, 'fogx', rx=6)
    d.text(1044, 318, '.fogx-trash/', cls='t')
    d.text(1044, 335, 'deleted backups, kept 30 days', cls='xs')
    d.arrow('M942,200 L1016,200')
    d.text(979, 192, 'NFS', cls='xs', anchor='middle')

    # --- other server
    d.box(1018, 434, 334, 72, 'native', 'Same FOG + fogx, its own key',
          ['its proxy answers only its own tasks;', 'fogx-copy pulls backups either way'], line_h=17)
    d.arrow('M1336,354 L1336,432', cls='line')
    d.arrow('M1336,432 L1336,356', cls='line')
    d.text(1326, 385, 'copy: read-only NFS, SHA-256', cls='xs', anchor='end')

    # --- notifications
    d.box(1018, 584, 334, 62, 'fogx', 'notify/fog_notify.py', ['events.json → your HTTP endpoint'], line_h=17)
    d.arrow('M942,540 L975,540 L975,615 L1016,615')

    # --- legend
    for i, (cls, t) in enumerate([('native', 'FOG 1.6.1, unchanged'), ('fogx', 'added by fogx'), ('app', 'FogBackup')]):
        d.rect(1018, 726 + i * 26, 22, 16, cls, rx=3)
        d.text(1048, 739 + i * 26, t, cls='t')
    d.rect(1200, 726, 22, 16, 'hw', rx=3); d.text(1230, 739, 'hardware', cls='t')

    # --- NFS path FOS <-> storage
    d.arrow('M432,520 L468,520 L468,840 L980,840 L980,230 L1016,230')
    d.text(720, 834, 'image read or written over NFS', cls='s', anchor='middle')
    d.num(860, 840, 4)

    # --- steps
    d.rect(30, 870, 1340, 190, 'zone', rx=12)
    d.text(48, 898, 'One backup, step by step', cls='zt')
    steps = [
        '1 FogBackup checks that the PC has no task on another server, registers it in FOG, creates a dated image and queues a capture task (fogx=os, fogx_disk=…).',
        "2 On “Restart now”, FogBackup sets a one-time network boot in the firmware (bcdedit) and restarts Windows. Before that click, nothing changes on the PC.",
        "3 The firmware boots from the network: the proxy DHCP answers because the PC has a task here, iPXE sees the task and loads FOS.",
        '4 FOS mounts the storage, fog.postinit loads fogx, fogx reads (backup) or writes (restore) only the partitions of the operating system.',
        '5 FOS reports its progress to FOG; FogBackup reads it through the API and shows it live (PCs and Activity screens, on any PC).',
        '6 FOS marks the task done and restarts the PC: Windows starts from its disk and FogBackup shows the outcome on its Home screen.',
    ]
    for i, t in enumerate(steps):
        d.text(48, 926 + i * 20, t, cls='t')
    d.text(48, 1048, 'A restore follows the same path with a deploy task. "Restore another PC" prepares the task from any working PC.', cls='s')
    d.save_to(os.path.join(OUT, '..', 'architecture.svg'))


# ---------------------------------------------------------------- 1. installation steps
def install_steps():
    lanes = ['Hypervisor', 'FOG server (Debian VM)', 'FOG web interface', 'Development PC', 'Windows PCs']
    lane_cls = ['hw', 'native', 'native', 'app', 'app']
    steps = [
        (0, 'Create the VM', '§3–4', ['Debian 13, static address', '2 vCPU · 4 GB RAM · 32 GB', 'images: big disk or NAS share']),
        (1, 'Install FOG 1.6.1', '§5', ['official installfog.sh', 'no DHCP service of its own', 'a few FOG settings']),
        (1, 'Install fogx', '§6', ['copy this repository', 'fill in site.conf', 'sudo install.sh ./site.conf']),
        (4, 'Check network boot', '§6.4, §7', ['one PC: F12 → IPv4', 'no task yet: no answer (filter)', 'the PC shows in unknown.json']),
        (2, 'Access key', '§9.1', ['role FogBackup', 'user fogbackup (API only)', 'Issue Token → fog_…']),
        (3, 'Publish FogBackup', '§9.2–9.3', ['tools/publish-vm.sh [site.conf]', 'once per FOG server', '→ the server serves the .exe']),
        (4, 'On each PC', '§9.4, GUIDE', ['Get-FogBackup.bat: installs,', 'adds this server by itself', 'Settings: paste the key']),
    ]
    lw, x0, top, row, bh = 268, 30, 124, 100, 84
    H = top + len(steps) * row + 10
    d = Diagram(1400, H, 'Installation, step by step',
                'Read from top to bottom. Each column is a place where you work; each box gives its section of INSTALL.md.')
    for i, name in enumerate(lanes):
        d.rect(x0 + i * lw + 4, 74, lw - 8, H - 84, 'zone', rx=12)
        d.text(x0 + i * lw + 20, 100, name, cls='zt')
    prev = None
    for k, (lane, title, ref, lines) in enumerate(steps):
        x = x0 + lane * lw + 18
        y = top + k * row
        w = lw - 36
        d.rect(x, y, w, bh, lane_cls[lane] if lane != 1 else 'fogx' if k == 2 else 'native')
        d.num(x + 4, y + 4, k + 1, r=12)
        d.text(x + 24, y + 22, title, cls='bt')
        d.text(x + w - 10, y + 22, ref, cls='xs', anchor='end')
        for j, ln in enumerate(lines):
            d.text(x + 14, y + 42 + j * 16, ln, cls='s')
        cx = x + w / 2
        if prev:
            px, py = prev
            mid = py + (y - py) / 2
            d.arrow(f'M{px},{py} L{px},{mid} L{cx},{mid} L{cx},{y - 2}')
        prev = (cx, y + bh)
    d.save('install-steps.svg')


# ---------------------------------------------------------------- 2. network boot sequence
def network_boot():
    cols = [
        (150, 'This PC', 'firmware → iPXE → FOS', 'hw'),
        (440, 'DHCP server of the LAN', 'box, router or NAS', 'native'),
        (720, 'Proxy DHCP + PXE filter', 'dnsmasq on the FOG server (fogx)', 'fogx'),
        (990, 'FOG: TFTP and web', 'boot files, iPXE, API', 'native'),
        (1250, 'Image storage', 'FOG disk or NAS (NFS)', 'native'),
    ]
    H = 780
    d = Diagram(1400, H, 'Network boot: how a PC reaches FOG',
                'Time flows downwards. The LAN keeps its own DHCP server; the FOG server only tells PXE clients which file to boot, '
                'and only to PCs that have a task on it.')
    for x, t, s_, c in cols:
        d.rect(x - 115, 74, 230, 58, c)
        d.text(x, 98, t, cls='bt', anchor='middle')
        d.text(x, 117, s_, cls='s', anchor='middle')
        d.arrow(f'M{x},132 L{x},{H - 60}', cls='thin')
    # activation bars of the PC: firmware (hardware), iPXE (FOG), FOS with fogx loaded (blue)
    phases = [(220, 410, 'hw', 'UEFI firmware'), (442, 580, 'native', 'iPXE'), (612, 710, 'fogx', 'FOS + fogx')]
    for y1, y2, c, t in phases:
        d.rect(142, y1, 16, y2 - y1, c, rx=3)
        d.text(134, (y1 + y2) / 2 + 4, t, cls='s', anchor='end')

    def msg(n, x1, x2, y, label, sub=None):
        x1b = x1 + (8 if x2 > x1 else -8)
        d.arrow(f'M{x1b},{y} L{x2 - (2 if x2 > x1 else -2)},{y}')
        lx = min(x1, x2) + 40
        d.num(lx - 18, y - 14, n, r=10)
        d.text(lx, y - 9, label, cls='t halo')
        if sub:
            d.text(lx, y + 16, sub, cls='xs halo')

    # step 0: before the restart, FogBackup has queued the task; fogx-pxe-sync lists the PC
    d.num(738, 166, 0, r=10)
    d.text(756, 171, 'fogx-pxe-sync (every 10 s): this PC has a task here →', cls='t halo')
    d.text(756, 189, 'its MAC address goes on the list of PCs the proxy answers', cls='xs halo')
    msg(1, 150, 720, 240, 'DHCP request of a PXE client (broadcast: everyone hears it)')
    d.raw('<circle cx="440" cy="240" r="4" fill="#334155"/>')
    msg(2, 440, 150, 300, 'an IP address, as for any device')
    msg(3, 720, 150, 360, "on the list: the boot file of this PC's profile, no address",
        'not on the list: no answer, the PC starts from its disk · standard: snponly.efi · Secure Boot: shim + signed iPXE')
    msg(4, 150, 990, 460, 'TFTP: download the boot file → iPXE starts')
    msg(5, 150, 990, 520, 'HTTP: boot.php?mac=… → is a task queued for me?')
    msg(6, 990, 150, 570, 'yes: FOS kernel and init (HTTP)')
    msg(7, 150, 1250, 640, 'NFS: mount the images; fog.postinit loads fogx; copy the partitions')
    msg(8, 150, 990, 700, 'progress reports, then "task complete" → the PC restarts into Windows')
    d.text(30, H - 22, 'What you must not do: enable the PXE options of the LAN\'s DHCP server, or run a second DHCP server. '
           'Several FOG servers can share the LAN when each filters (PXE_FILTER=tasks).', cls='s')
    d.save('network-boot.svg')


# ---------------------------------------------------------------- 3. access key
def access_key():
    H = 600
    d = Diagram(1400, H, "FogBackup's access key: three objects in FOG, one paste per PC",
                'Done once per FOG server, in the FOG web interface (INSTALL.md §9.1). The key can do only what the role allows.')
    xs, y, w, h = [30, 370, 710, 1050], 82, 320, 362
    # card 1: role
    x = xs[0]
    d.rect(x, y, w, h, 'native')
    d.num(x + 4, y + 4, 1, r=12)
    d.text(x + 24, y + 24, 'Role  FogBackup', cls='bt')
    d.text(x + 16, y + 44, 'Roles → Create New Role → Permissions', cls='s')
    cols = ['View', 'Create', 'Edit', 'Delete', 'Task']
    rows = [('Hosts', [1, 1, 1, 0, 1]), ('Images', [1, 1, 0, 1, 0]), ('Storage Groups', [1, 0, 0, 0, 0]), ('Tasks', [1, 0, 0, 0, 0])]
    gx, gy = x + 120, y + 76
    for i, c in enumerate(cols):
        d.text(gx + i * 39 + 6, gy, c, cls='xs', anchor='middle')
    for r, (name, v) in enumerate(rows):
        ry = gy + 14 + r * 26
        d.text(x + 16, ry + 11, name, cls='t')
        for i, on in enumerate(v):
            d.check(gx + i * 39, ry, bool(on))
    d.text(x + 16, y + 206, 'every other row: nothing ticked', cls='xs')
    d.check(x + 16, y + 222, False)
    d.text(x + 34, y + 233, 'Administrator (full access)', cls='t')
    d.text(x + 16, y + 268, 'Task Types tab', cls='s', weight=700)
    d.check(x + 16, y + 280, True); d.text(x + 34, y + 291, 'Capture', cls='t')
    d.check(x + 110, y + 280, True); d.text(x + 128, y + 291, 'Deploy', cls='t')
    d.check(x + 16, y + 304, False); d.text(x + 34, y + 315, 'All task types, including later ones', cls='t')
    d.text(x + 16, y + 344, 'no users, settings or storage nodes', cls='xs')
    # card 2: user
    x = xs[1]
    d.rect(x, y, w, h, 'native')
    d.num(x + 4, y + 4, 2, r=12)
    d.text(x + 24, y + 24, 'User  fogbackup', cls='bt')
    d.text(x + 16, y + 44, 'Users → Create New User', cls='s')
    d.text(x + 16, y + 80, 'User Name', cls='s')
    d.rect(x + 100, y + 64, 200, 24, 'white', rx=4); d.text(x + 108, y + 81, 'fogbackup', cls='t mono')
    d.check(x + 16, y + 106, True); d.text(x + 34, y + 117, 'API Only Account', cls='t', weight=700)
    d.text(x + 34, y + 136, 'a service account: it may hold API', cls='xs')
    d.text(x + 34, y + 151, 'tokens and can never sign in', cls='xs')
    d.text(x + 34, y + 166, 'to this interface', cls='xs')
    d.text(x + 16, y + 202, 'Roles tab', cls='s', weight=700)
    d.check(x + 16, y + 214, True); d.text(x + 34, y + 225, 'FogBackup', cls='t')
    d.check(x + 16, y + 238, False); d.text(x + 34, y + 249, 'Administrator', cls='t')
    d.text(x + 16, y + 292, 'no password, no web sign-in:', cls='s')
    d.text(x + 16, y + 310, 'only its tokens can be used', cls='s')
    # card 3: token
    x = xs[2]
    d.rect(x, y, w, h, 'native')
    d.num(x + 4, y + 4, 3, r=12)
    d.text(x + 24, y + 24, 'Token', cls='bt')
    d.text(x + 16, y + 44, 'user fogbackup → API → Issue Token', cls='s')
    d.text(x + 16, y + 80, 'Name', cls='s')
    d.rect(x + 80, y + 64, 220, 24, 'white', rx=4); d.text(x + 88, y + 81, 'FogBackup PCs', cls='t')
    d.text(x + 16, y + 112, 'Expires', cls='s')
    d.rect(x + 80, y + 96, 220, 24, 'white', rx=4); d.text(x + 88, y + 113, '(empty: no expiry)', cls='xs')
    d.rect(x + 16, y + 140, 288, 150, 'white', rx=6, extra='stroke="#334155" stroke-width="1.6"')
    d.text(x + 30, y + 164, 'Copy this token now', cls='bt')
    d.rect(x + 30, y + 178, 260, 26, 'native', rx=4); d.text(x + 40, y + 196, 'fog_••••••••••••••••••••', cls='t mono')
    d.text(x + 30, y + 226, 'Shown only this once:', cls='t', fill='#b42318', weight=700)
    d.text(x + 30, y + 244, 'copy it into a password manager', cls='t', fill='#b42318')
    d.rect(x + 230, y + 256, 60, 24, 'fogx', rx=4); d.text(x + 260, y + 273, 'Done', cls='t', anchor='middle')
    d.text(x + 16, y + 316, 'FOG keeps only a hash of it', cls='xs')
    d.text(x + 16, y + 332, 'all tokens: FOG Configuration → API Tokens', cls='xs')
    # card 4: FogBackup
    x = xs[3]
    d.rect(x, y, w, h, 'app')
    d.num(x + 4, y + 4, 4, r=12)
    d.text(x + 24, y + 24, 'FogBackup, on each PC', cls='bt')
    d.text(x + 16, y + 44, 'Settings screen, the first time', cls='s')
    d.text(x + 16, y + 80, 'Server', cls='s')
    d.rect(x + 90, y + 64, 210, 24, 'white', rx=4); d.text(x + 98, y + 81, 'https://192.0.2.10/fog', cls='t mono')
    d.text(x + 16, y + 112, 'Access key', cls='s')
    d.rect(x + 90, y + 96, 210, 24, 'white', rx=4); d.text(x + 98, y + 113, '••••••••••••••', cls='t mono')
    d.rect(x + 16, y + 136, 130, 28, 'white', rx=4); d.text(x + 81, y + 155, 'Test connection', cls='t', anchor='middle')
    d.rect(x + 156, y + 136, 70, 28, 'fogx', rx=4); d.text(x + 191, y + 155, 'Save', cls='t', anchor='middle')
    d.text(x + 16, y + 196, '✔ FOG server connected', cls='t', fill='#1f7a44', weight=700)
    d.text(x + 16, y + 232, 'Windows encrypts the key for this', cls='s')
    d.text(x + 16, y + 250, 'PC only (DPAPI): paste it again on', cls='s')
    d.text(x + 16, y + 268, 'every PC. One key can serve all PCs,', cls='s')
    d.text(x + 16, y + 286, 'or one key per group of PCs.', cls='s')
    for i in range(3):
        x1 = xs[i] + w + 2
        d.arrow(f'M{x1},{y + h / 2} L{xs[i + 1] - 2},{y + h / 2}')
    # lost key strip
    sy = 470
    d.rect(30, sy, 1340, 110, 'zone', rx=12)
    d.text(48, sy + 26, 'Lost or leaked key', cls='zt')
    d.text(48, sy + 48, 'never shown again, and that is fine:', cls='s')
    steps = [('Issue a new token', '(card 3)'), ('Paste it on the PCs', '(card 4)'),
             ('Old token: Disable selected', 'or Delete selected'), ('Last Used column', 'tells if a key is still used')]
    bx = 330
    for i, (a, b) in enumerate(steps):
        d.rect(bx, sy + 30, 230, 56, 'warn' if i == 2 else 'white')
        d.text(bx + 14, sy + 54, a, cls='bt')
        d.text(bx + 14, sy + 73, b, cls='s')
        if i < 2:
            d.arrow(f'M{bx + 232},{sy + 58} L{bx + 256},{sy + 58}')
        bx += 260
    d.save('access-key.svg')


# ---------------------------------------------------------------- 4. partitions: backup and restore
SEG = {'efi': ('EFI', 50), 'msr': ('MSR', 34), 'c': ('Windows C:', 360), 'rec': ('Recovery', 70), 'd': ('Data D:', 206)}


def disk_bar(d, x, y, parts, h=46):
    """parts: list of (key, width, style) with style in written/kept/empty/hidden."""
    cx = x
    for key, w, style in parts:
        name = SEG[key][0]
        if style == 'written':
            d.rect(cx, y, w, h, 'fogx', rx=3)
        elif style == 'kept':
            d.raw(f'<rect x="{cx}" y="{y}" width="{w}" height="{h}" rx="3" fill="url(#hatch)" stroke="#9aa3ae" stroke-width="1.2"/>')
        else:
            d.rect(cx, y, w, h, 'empty', rx=3)
        label = name if w >= 60 or len(name) <= 3 else name.split()[0]
        if key == 'rec' and w < 70:
            label = 'Rec.'
        d.text(cx + w / 2, y + h / 2 + 5, label, cls='t' if w > 40 else 'xs', anchor='middle',
               weight=700 if style == 'written' else None)
        cx += w
    return cx


def partitions():
    H = 820
    d = Diagram(1400, H, 'What is backed up, and what a restore writes',
                'Blue: written from the backup. Hatched: never read, never written. Dashed: recreated empty. Widths are indicative.')
    # backup
    d.rect(30, 74, 1340, 240, 'zone', rx=12)
    d.text(48, 100, 'Backup', cls='zt')
    d.text(48, 128, 'The Windows disk of the PC', cls='s')
    base = [('efi', 50, 'written'), ('msr', 34, 'written'), ('c', 360, 'written'), ('rec', 70, 'written'), ('d', 206, 'kept')]
    end = disk_bar(d, 48, 140, base)
    d.arrow('M48,198 L48,206 L562,206 L562,198', cls='thin')
    d.text(305, 226, 'backed up: Windows and everything it needs to start', cls='t', anchor='middle', weight=700)
    d.arrow('M564,198 L564,206 L768,206 L768,198', cls='thin')
    d.text(666, 226, 'never read', cls='t', anchor='middle', weight=700)
    d.text(666, 244, 'unless ticked (rare)', cls='xs', anchor='middle')
    d.arrow('M790,163 L878,163')
    d.rect(884, 112, 466, 182, 'native')
    d.text(900, 136, 'Image  <pc>-os-<date>  on the FOG storage', cls='bt')
    disk_bar(d, 900, 150, [('efi', 50, 'written'), ('msr', 34, 'written'), ('c', 240, 'written'), ('rec', 70, 'written')], h=36)
    d.text(900, 212, 'one dated image per backup: the history is kept', cls='s')
    d.text(900, 232, 'a data partition only when ticked: <pc>-osdata-<date>', cls='s')
    d.text(900, 252, 'for a smaller disk, the server builds <image>-small', cls='s')
    d.text(900, 272, 'the PC\'s disk is only read, never resized', cls='s')
    # restores
    d.rect(30, 332, 1340, H - 350, 'zone', rx=12)
    d.text(48, 358, 'Restore: the disk afterwards', cls='zt')
    rows = [
        ('Same disk', 'Windows damaged, failed update', 'partition table kept; D: untouched',
         [('efi', 50, 'written'), ('msr', 34, 'written'), ('c', 360, 'written'), ('rec', 70, 'written'), ('d', 206, 'kept')]),
        ('New or wiped disk', '"The disk was replaced or wiped"', 'table rebuilt, same GUIDs; D: recreated empty',
         [('efi', 50, 'written'), ('msr', 34, 'written'), ('c', 360, 'written'), ('rec', 70, 'written'), ('d', 206, 'empty')]),
        ('Larger disk', 'same tick, bigger disk', 'C: and D: grow in proportion',
         [('efi', 50, 'written'), ('msr', 34, 'written'), ('c', 410, 'written'), ('rec', 70, 'written'), ('d', 236, 'empty')]),
        ('Smaller disk', '+ "The new disk is smaller"', 'from the reduced copy <image>-small',
         [('efi', 50, 'written'), ('msr', 34, 'written'), ('c', 270, 'written'), ('rec', 70, 'written'), ('d', 136, 'empty')]),
        ('-osdata- backup, box ticked', '"Also put back Data (D:)…"', 'D: back to the date of the backup too',
         [('efi', 50, 'written'), ('msr', 34, 'written'), ('c', 360, 'written'), ('rec', 70, 'written'), ('d', 206, 'written')]),
    ]
    y = 378
    for title, how, effect, parts in rows:
        d.text(48, y + 20, title, cls='bt')
        d.text(48, y + 39, how, cls='s')
        x_end = disk_bar(d, 330, y + 4, parts)
        d.text(x_end + 16, y + 32, effect, cls='t')
        y += 88
    d.save('partitions.svg')


# ---------------------------------------------------------------- 5. which restore
def restore_choice():
    H = 930
    d = Diagram(1400, H, 'Which restore? A decision in three questions',
                'Green: what you do in FogBackup. Yellow: a question. Nothing is written to the PC before its last click (or F12).')
    d.rect(520, 74, 360, 46, 'white')
    d.text(700, 103, 'A PC must go back to an earlier backup', cls='bt', anchor='middle')
    d.arrow('M700,120 L700,152')
    d.rect(470, 154, 460, 56, 'hw')
    d.text(700, 180, 'Does Windows still start on it,', cls='bt', anchor='middle')
    d.text(700, 199, 'with the same disk?', cls='bt', anchor='middle')
    # yes branch
    d.arrow('M470,182 L290,182 L290,250')
    d.text(380, 174, 'yes', cls='t halo', weight=700)
    d.box(60, 252, 460, 176, 'app', 'On that PC: Restore', [
        '1  choose the backup (date)',
        '2  read the before / after comparison',
        '3  tick the confirmation → Restore',
        '4  red banner: Restart and restore',
        ('the PC restores and returns to Windows;', 's'),
        ('D: is not touched', 's')], sub='"Restore this PC" in the guide', line_h=19)
    d.box(60, 452, 460, 112, 'white', '-osdata- backup (data partition inside)', [
        ('"Also put back Data (D:)…" brings D: back to the', 's'),
        ('date of the backup: changes since then are lost.', 's'),
        ('Unticked: D: stays as it is.', 's')], line_h=19)
    d.box(60, 588, 460, 92, 'white', 'Changed your mind?', [
        ('Cancel, or leave the screen: FOG is cleaned up,', 's'),
        ('nothing happened on the PC.', 's')], line_h=19)
    # no branch
    d.arrow('M930,182 L1110,182 L1110,250')
    d.text(1000, 174, 'no', cls='t halo', weight=700)
    d.box(880, 252, 460, 80, 'app', 'On any working PC: Restore another PC', [
        ('choose the PC to restore, then its backup', 's')], line_h=19)
    d.arrow('M1110,332 L1110,362')
    d.rect(880, 364, 460, 50, 'hw'); d.text(1110, 395, 'Was the disk replaced or wiped?', cls='bt', anchor='middle')
    d.arrow('M880,389 L742,389')
    d.text(850, 381, 'no', cls='t halo', weight=700, anchor='end')
    d.box(560, 364, 180, 50, 'app', 'tick nothing', top=31)
    d.arrow('M1110,414 L1110,444')
    d.text(1120, 434, 'yes', cls='t halo', weight=700)
    d.box(880, 446, 460, 72, 'app', 'tick "The disk was replaced or wiped"', [
        ('+ its confirmation: the whole disk is erased', 's')], line_h=19)
    d.arrow('M1110,518 L1110,548')
    d.rect(880, 550, 460, 50, 'hw'); d.text(1110, 581, 'Is the new disk smaller?', cls='bt', anchor='middle')
    d.arrow('M1110,600 L1110,630')
    d.text(1120, 620, 'yes', cls='t halo', weight=700)
    d.box(880, 632, 460, 92, 'app', 'also tick "The new disk is smaller…"', [
        ('needs the reduced copy; if missing, run on the server:', 's'),
        ('sudo fogx-shrink <backup>   (20 to 25 min)', 't mono')], line_h=19)
    # merge
    d.arrow('M880,575 L650,575 L650,770')
    d.text(850, 567, 'no', cls='t halo', weight=700, anchor='end')
    d.arrow('M650,414 L650,575', cls='plain')
    d.arrow('M1110,724 L1110,748 L700,748 L700,770')
    d.box(560, 772, 780, 130, 'app', 'Prepare the restore, then start the PC from the network', [
        'Windows still starts there: FogBackup → Home → Restart and do it now',
        'Otherwise: cable plugged in, power on, F12 at the logo → the IPv4 entry',
        ('The progress card follows it to the end; the PC restarts into Windows by itself.', 's')], line_h=21)
    d.save('restore-choice.svg')


# ---------------------------------------------------------------- 6. Secure Boot: trust FOG
def secure_boot():
    H = 620
    d = Diagram(1400, H, 'Secure Boot: have FOG trusted, once per PC',
                'Schematic screens (layout simplified, wording as shown on the PC). Sit in front of the PC: screen 3 waits only 10 seconds.')
    xs, ys, w, h = [30, 375, 720, 1065], [80, 350], 305, 190

    def screen(i, kind, title, items, sel=None, note=None):
        x, y = xs[i % 4], ys[i // 4]
        if kind == 'app':
            d.rect(x, y, w, h, 'app')
            d.rect(x, y, w, 26, 'white', rx=8)
            d.text(x + 24, y + 18, 'FogBackup', cls='s', weight=700)
            d.text(x + 14, y + 52, title, cls='bt')
            cy = y + 76
            for it in items:
                if it.startswith('['):
                    cy += 6
                    d.rect(x + 14, cy - 16, 150, 26, 'fogx', rx=4)
                    d.text(x + 89, cy + 2, it.strip('[]'), cls='t', anchor='middle', weight=700)
                    cy += 34
                else:
                    d.text(x + 14, cy, it, cls='s')
                    cy += 20
        else:
            bg = '#0b0f14' if kind == 'fog' else '#1f3fa8'
            fg = '#cbd5e1' if kind == 'fog' else '#e5e7eb'
            d.raw(f'<rect x="{x}" y="{y}" width="{w}" height="{h}" rx="6" fill="{bg}"/>')
            d.raw(f'<text x="{x + 14}" y="{y + 26}" class="mono" fill="#ffffff" font-weight="700">{escape(title)}</text>')
            cy = y + 54
            for j, it in enumerate(items):
                if j == sel:
                    hl = '#e5e7eb' if kind == 'fog' else '#ffffff'
                    d.raw(f'<rect x="{x + 8}" y="{cy - 14}" width="{w - 16}" height="20" fill="{hl}"/>')
                    d.raw(f'<text x="{x + 14}" y="{cy}" class="mono" fill="{bg}" font-weight="700">{escape(it)}</text>')
                else:
                    d.raw(f'<text x="{x + 14}" y="{cy}" class="mono" fill="{fg}">{escape(it)}</text>')
                cy += 22
        d.num(x + 4, y + 4, i + 1, r=12, fill='#d14343' if i == 2 else '#0f172a')
        if note:
            d.text(x, y + h + 22, note[0], cls='t', weight=700)
            if len(note) > 1:
                d.text(x, y + h + 40, note[1], cls='s')
        if i % 4 < 3:
            d.arrow(f'M{x + w + 3},{y + h / 2} L{xs[i % 4 + 1] - 3},{y + h / 2}')

    screen(0, 'app', 'Trust FOG', ['Secure Boot is on: this PC', 'must trust FOG once', '[Prepare]', '[Restart now]'],
           note=('Trust FOG… → Prepare → Restart now', 'the PC starts from the network'))
    screen(1, 'fog', 'FOG menu', ['Boot from hard disk', '...', 'Enroll Secure Boot Key', '  (MOK attended setup)', '...'], sel=2,
           note=('Arrow keys, then Enter', 'the menu waits 15 seconds'))
    screen(2, 'mok', 'Shim UEFI key management', ['', 'Press any key to perform', 'MOK management', '', 'Booting in 10 seconds'],
           note=('Press a key within 10 seconds', 'missed: Start again… in FogBackup'))
    screen(3, 'mok', 'Perform MOK management', ['Continue boot', 'Enroll key from disk', 'Enroll hash from disk'], sel=1,
           note=('Enroll key from disk', ''))
    screen(4, 'mok', 'Select Key', ['EFI system partition', '...', 'iPXE', '  → MOK.der'], sel=2,
           note=('the last iPXE volume → MOK.der', ''))
    screen(5, 'mok', '[Enroll MOK]', ['View key 0', 'Continue'], sel=1,
           note=('optional: View key 0', 'shows "FOG Secure Boot CA"; then Continue'))
    screen(6, 'mok', 'Enroll the key(s)?', ['No', 'Yes', '', 'then: Reboot'], sel=1,
           note=('Yes → Reboot', 'Windows starts again'))
    screen(7, 'app', 'Did the PC enrol the key?', ['[Yes, it is done]', 'Home: the Secure Boot line', 'turns green ("trusts FOG")'],
           note=('Yes, it is done', 'backups and restores now work with Secure Boot on'))
    d.save('secure-boot.svg')


# ---------------------------------------------------------------- 7. timeline of a backup and a restore
def timeline():
    H = 500
    d = Diagram(1400, H, 'What happens after each click',
                'Orange: your click. Up to the second click, only FOG has been prepared: Cancel leaves the PC exactly as it was.')
    W, gap, x0 = 207, 15, 34

    def row(y, title, stages):
        d.text(34, y, title, cls='zt')
        # bands
        safe_w = 2 * W + gap
        d.rect(x0, y + 12, safe_w, 24, 'app', rx=5)
        d.text(x0 + safe_w / 2, y + 29, 'Cancel at any time: nothing changed on the PC', cls='s', anchor='middle')
        run_x = x0 + 3 * (W + gap)
        run_w = 2 * W + gap
        d.rect(run_x, y + 12, run_w, 24, 'hw', rx=5)
        d.text(run_x + run_w / 2, y + 29, 'Windows is shut down: do not switch the PC off', cls='s', anchor='middle')
        for i, (t, click, lines) in enumerate(stages):
            x = x0 + i * (W + gap)
            yy = y + 46
            pts = f'{x},{yy} {x + W - 14},{yy} {x + W},{yy + 55} {x + W - 14},{yy + 110} {x},{yy + 110} {x + 14},{yy + 55}' if i else \
                  f'{x},{yy} {x + W - 14},{yy} {x + W},{yy + 55} {x + W - 14},{yy + 110} {x},{yy + 110}'
            cls = 'fogx' if not click else 'hw'
            fill = 'style="fill:#ffe6cc;stroke:#e07b00;stroke-width:1.6"' if click else ''
            d.raw(f'<polygon points="{pts}" class="{cls}" {fill}/>')
            tx = x + (22 if i else 12)
            d.text(tx, yy + 24, t, cls='bt')
            for j, ln in enumerate(lines):
                d.text(tx, yy + 46 + j * 17, ln, cls='s')

    row(92, 'Back up this PC', [
        ('Restart and back up', True, ['options, note,', 'then this button']),
        ('FOG prepared', False, ['image and task created', 'FogBackup waits', 'no countdown']),
        ('Restart now', True, ['fast startup, hibernation', 'off; one network boot', 'is scheduled']),
        ('Network boot', False, ['FOS loads, fogx', 'picks the disk and', 'the partitions']),
        ('Copy', False, ['3 to 5 minutes', 'live progress in', 'FogBackup, any PC']),
        ('Back in Windows', False, ['by itself', '"Backup finished"', 'notification']),
    ])
    row(300, 'Restore this PC', [
        ('Restart and restore', True, ['backup (date),', 'comparison, tick,', 'then this button']),
        ('FOG prepared', False, ['red banner names', 'the date and what', 'will be replaced']),
        ('Restart and restore', True, ['one network boot', 'is scheduled', '']),
        ('Network boot', False, ['fogx checks the disk', 'matches the backup,', 'else stops, no write']),
        ('Write', False, ['C: and boot', 'partitions; D: is', 'not touched']),
        ('Back in Windows', False, ['by itself', '"Restore finished"', 'notification']),
    ])
    d.save('timeline.svg')


if __name__ == '__main__':
    architecture()
    install_steps()
    network_boot()
    access_key()
    partitions()
    restore_choice()
    secure_boot()
    timeline()
