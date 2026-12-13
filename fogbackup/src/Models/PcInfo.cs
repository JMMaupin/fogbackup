namespace FogBackup.Models;

// Role of a partition, same classification as fogx (fos-extension/fogx.sh)
public enum PartitionRole { Efi, Msr, Windows, Recovery, Data, Other }

public sealed record PartitionInfo(
    int Number,
    PartitionRole Role,
    long Offset,
    long Size,
    char? DriveLetter,
    string? Label,
    string? FileSystem,
    long? FreeBytes,
    Guid? GptType,
    Guid? PartitionGuid,
    // Space used on the volume (volume size − free space); null if the
    // partition has no readable file system (MSR…)
    long? UsedBytes = null,
    // Windows boot partition (IsSystem): the EFI partition Windows started from,
    // according to the BCD; it can be on another disk than C:
    bool IsSystem = false)
{
    // Partitions that fogx always backs up; data ones only on request
    public bool IsBackedUp => Role != PartitionRole.Data && Role != PartitionRole.Other;

    // Name as Explorer shows it: "NVME (F:)", "Data (F:)" without a label
    public string DisplayName
    {
        get
        {
            var name = string.IsNullOrWhiteSpace(Label) ? "Data" : Label!.Trim();
            return DriveLetter is char c ? $"{name} ({c}:)" : name;
        }
    }
}

public sealed record DiskInfo(
    int Number,
    string FriendlyName,
    long Size,
    string PartitionStyle,
    string BusType,
    bool HoldsWindows,
    IReadOnlyList<PartitionInfo> Partitions,
    // Identifier of the partition table, as Linux reads it (PTUUID): GUID of a
    // GPT disk, or MBR signature as 8 hexadecimal digits. It follows the disk
    // from one slot to another; fogx uses it to find the Windows disk.
    string? DiskId = null,
    // Disk offline in Windows; reason 4 = "Collision" (same identifier as
    // another disk: a clone)
    bool IsOffline = false,
    int OfflineReason = 0);

public enum CheckState { Ok, Warning, Failed, Unknown }

// Check shown on the home screen ("Ready to back up")
public sealed record ReadinessCheck(string Id, string Title, CheckState State, string? Detail = null);

public sealed record PcInfo(
    string ComputerName,
    string Manufacturer,
    string Model,
    string OsName,
    string Firmware,
    IReadOnlyList<DiskInfo> Disks,
    IReadOnlyList<ReadinessCheck> Checks,
    bool SecureBootOn = false)
{
    public DiskInfo? WindowsDisk => Disks.FirstOrDefault(d => d.HoldsWindows);

    // Disk that holds the Windows boot partition
    public DiskInfo? SystemDisk => Disks.FirstOrDefault(d => d.Partitions.Any(p => p.IsSystem));

    // Windows starts from another disk than its own (installed with several
    // disks plugged in): removing that other disk stops Windows from starting,
    // and a full backup of the Windows disk would not start on its own. Only C:
    // can then be backed up.
    public bool StartsFromOtherDisk =>
        WindowsDisk is { } w && SystemDisk is { } s && s.Number != w.Number;
}
