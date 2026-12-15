# 4 MiB FAT12 image holding EFI/BOOT/BOOTX64.EFI (the UEFI "El Torito" boot
# image of the FogBackup NetBoot ISO)
import struct, sys

src, out = sys.argv[1], sys.argv[2]
data = open(src, "rb").read()

SECT, SPC, RES, NFATS, ROOTENT, TOTAL, FATSZ = 512, 4, 1, 2, 512, 8192, 6
CL = SECT * SPC
root_sects = ROOTENT * 32 // SECT
data_start = RES + NFATS * FATSZ + root_sects
nclusters = (TOTAL - data_start) // SPC
assert nclusters < 4085 and (nclusters + 2) * 3 // 2 <= FATSZ * SECT

img = bytearray(TOTAL * SECT)
bs = struct.pack("<3s8sHBHBHHBHHHII", b"\xEB\x3C\x90", b"FOGNETBT", SECT, SPC, RES, NFATS,
                 ROOTENT, TOTAL, 0xF8, FATSZ, 32, 2, 0, 0)
bs += struct.pack("<BBBI11s8s", 0x80, 0, 0x29, 0x46424E42, b"FOGNETBOOT ", b"FAT12   ")
img[:len(bs)] = bs
img[510:512] = b"\x55\xAA"

fat = [0] * (nclusters + 2)
fat[0], fat[1] = 0xFF8, 0xFFF
next_free = 2

def alloc(nbytes):
    global next_free
    n = max(1, -(-nbytes // CL))
    first = next_free
    for i in range(n):
        c = first + i
        fat[c] = c + 1 if i < n - 1 else 0xFFF
    next_free += n
    assert next_free <= nclusters + 2
    return first

def cl_off(c):
    return (data_start + (c - 2) * SPC) * SECT

def entry(name83, attr, cluster, size):
    # fixed date and time: 2026-12-15 12:00
    t = (12 << 11)
    d = ((2026 - 1980) << 9) | (12 << 5) | 15
    return struct.pack("<11sBBBHHHHHHHI", name83, attr, 0, 0, t, d, d, 0, t, d, cluster, size)

efi_c = alloc(CL)
boot_c = alloc(CL)
file_c = alloc(len(data))

root_off = (RES + NFATS * FATSZ) * SECT
img[root_off:root_off + 32] = entry(b"FOGNETBOOT ", 0x08, 0, 0)
img[root_off + 32:root_off + 64] = entry(b"EFI        ", 0x10, efi_c, 0)

o = cl_off(efi_c)
img[o:o + 96] = entry(b".          ", 0x10, efi_c, 0) + entry(b"..         ", 0x10, 0, 0) \
    + entry(b"BOOT       ", 0x10, boot_c, 0)
o = cl_off(boot_c)
img[o:o + 96] = entry(b".          ", 0x10, boot_c, 0) + entry(b"..         ", 0x10, efi_c, 0) \
    + entry(b"BOOTX64 EFI", 0x20, file_c, len(data))
o = cl_off(file_c)
img[o:o + len(data)] = data

fatb = bytearray(FATSZ * SECT)
for i in range(0, len(fat), 2):
    a = fat[i]
    b = fat[i + 1] if i + 1 < len(fat) else 0
    j = i * 3 // 2
    fatb[j] = a & 0xFF
    fatb[j + 1] = ((a >> 8) & 0x0F) | ((b & 0x0F) << 4)
    fatb[j + 2] = (b >> 4) & 0xFF
for k in range(NFATS):
    s = (RES + k * FATSZ) * SECT
    img[s:s + len(fatb)] = fatb

open(out, "wb").write(img)
print(f"{out}: {len(img)} bytes, {nclusters} clusters, file in clusters {file_c}..{next_free - 1}")
