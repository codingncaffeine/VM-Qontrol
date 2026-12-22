using VmQontrol.Core.Machines;

namespace VmQontrol.Core.Media;

/// <summary>A system recognized from its disc where osinfo-db has no entry for it.</summary>
/// <param name="Guest">The profile the machine is made with.</param>
/// <param name="Name">The system's name, for the machine and the wizard.</param>
/// <param name="Text">One sentence for the wizard's disc line.</param>
public sealed record KnownDisc(GuestConfig Guest, string Name, string Text);

/// <summary>
/// Discs osinfo-db does not know, named by their volume label or, failing that, their file name: systems built on a
/// known distribution that still need their own handling (a firmware they insist on, their own size).
/// </summary>
public static class KnownDiscs
{
    /// <summary>The system on a disc with this volume label and file name, or <c>null</c> when it is not one of these.</summary>
    public static KnownDisc? Identify(string volumeId, string fileName)
    {
        var file = Path.GetFileName(fileName);
        // Omarchy (Arch Linux underneath) labels its discs OMARCHY_<year><month>.
        if (volumeId.StartsWith("OMARCHY", StringComparison.OrdinalIgnoreCase))
            return new KnownDisc(new GuestConfig { Os = "linux", OsInfoId = "http://archlinux.org/archlinux/rolling" }, "Omarchy", "Omarchy, built on Arch Linux.");
        // Bazzite (Fedora Atomic underneath): its live installer is labeled "Bazzite-Live", its older installer
        // "bazzite-x86_64-stable"; a renamed label still leaves the file's own name ("bazzite-…-live-amd64.iso").
        if (volumeId.StartsWith("bazzite", StringComparison.OrdinalIgnoreCase) || file.Contains("bazzite", StringComparison.OrdinalIgnoreCase))
            return new KnownDisc(new GuestConfig { Os = "linux", OsInfoId = GuestHardware.BazziteId }, "Bazzite", "Bazzite, built on Fedora. It needs UEFI firmware, 8 GB of memory and 50 GB of disk.");
        return null;
    }
}
