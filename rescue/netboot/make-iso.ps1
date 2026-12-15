# "FogBackup NetBoot" ISO: UEFI start (El Torito, no emulation) from
# the FAT image efiboot.img, with EFI\BOOT\BOOTX64.EFI also in the ISO tree
# (Ventoy)
param([string]$Tree, [string]$BootImg, [string]$Out)
$ErrorActionPreference = 'Stop'

Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
public static class IsoWriter {
    public static void Save(object comStream, string path) {
        var s = (IStream)comStream;
        using (var f = File.Create(path)) {
            var buf = new byte[1 << 20];
            IntPtr pRead = Marshal.AllocHGlobal(sizeof(int));
            try {
                while (true) {
                    s.Read(buf, buf.Length, pRead);
                    int n = Marshal.ReadInt32(pRead);
                    if (n <= 0) break;
                    f.Write(buf, 0, n);
                }
            } finally { Marshal.FreeHGlobal(pRead); }
        }
    }
}
'@

$bootStream = New-Object -ComObject ADODB.Stream
$bootStream.Open()
$bootStream.Type = 1
$bootStream.LoadFromFile($BootImg)

$boot = New-Object -ComObject IMAPI2FS.BootOptions
$boot.PlatformId = 0xEF      # UEFI
$boot.Emulation = 0          # no emulation
$boot.Manufacturer = 'FogBackup'
$boot.AssignBootImage($bootStream)

$fs = New-Object -ComObject IMAPI2FS.MsftFileSystemImage
$fs.FileSystemsToCreate = 3  # ISO 9660 + Joliet
$fs.VolumeName = 'FOGBACKUP_NETBOOT'
$fs.ChooseImageDefaultsForMediaType(13)  # DVD+R; free size
$fs.BootImageOptions = $boot
$fs.Root.AddTree($Tree, $false)
$result = $fs.CreateResultImage()
[IsoWriter]::Save($result.ImageStream, $Out)
$bootStream.Close()
"ISO : $Out ($((Get-Item $Out).Length) octets)"
