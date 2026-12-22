using VmQontrol.Core.Hosts;

namespace VmQontrol.Core.Machines;

/// <summary>The firmware a system should start with on this computer, and what goes wrong with the other kind.</summary>
/// <param name="Kind">The recommended firmware.</param>
/// <param name="SecureBoot">Secure Boot on (UEFI only).</param>
/// <param name="Tpm">A TPM 2.0 chip.</param>
/// <param name="Reason">Why, in one or two plain sentences.</param>
/// <param name="UefiProblem">What to say when the person chooses UEFI anyway; <c>null</c> when UEFI is fine.</param>
/// <param name="BiosProblem">What to say when the person chooses BIOS anyway; <c>null</c> when BIOS is fine.</param>
public sealed record FirmwareAdvice(FirmwareKind Kind, bool SecureBoot, bool Tpm, string Reason, string? UefiProblem = null, string? BiosProblem = null)
{
    /// <summary>The warning for a choice that goes against the advice, or <c>null</c> when that choice works too.</summary>
    public string? ProblemWith(FirmwareKind chosen) => chosen == Kind ? null : chosen == FirmwareKind.Uefi ? UefiProblem : BiosProblem;
}

/// <summary>
/// What a guest system's own Setup understands, so a new machine is made of parts it can use from the first screen.
/// </summary>
/// <param name="InboxDevicesOnly">Install on a SATA disk and an Intel network adapter (drivers every Windows since
/// Vista carries), whether or not the VirtIO driver disc is there: this system's Setup cannot load today's VirtIO drivers.</param>
/// <param name="NetworkModel">The adapter for <see cref="InboxDevicesOnly"/> machines.</param>
/// <param name="EasyInstall">Easy Install can answer this system's Setup.</param>
/// <param name="GuestToolsInstaller">The VirtIO guest tools installer runs on this system.</param>
/// <param name="Lean">Lean Windows applies (Windows 10 and 11 carry the extras it leaves out).</param>
public sealed record GuestDevices(bool InboxDevicesOnly, string NetworkModel, bool EasyInstall, bool GuestToolsInstaller, bool Lean);

/// <summary>
/// The hardware each guest system is given, by what that system itself supports. Sources: Microsoft's requirements
/// (Windows 11 needs UEFI, Secure Boot and a TPM; Windows 7 and Vista were made for BIOS computers and on UEFI need the
/// legacy video services a compatibility module provides; XP and older have no UEFI loader at all), the 64-bit UEFI
/// firmware's limit (it cannot start a 32-bit Windows), the drivers each Windows carries on its disc (AHCI and the
/// Intel adapter from Vista on; XP has the Realtek adapter), the virtio-win project's supported systems (its installer
/// and current drivers need Windows 10 or newer), and what this computer has installed.
/// </summary>
public static class GuestHardware
{
    /// <summary>The identifier VM Qontrol gives Bazzite, which osinfo-db has no entry for (<see cref="Media.KnownDiscs"/>).</summary>
    public const string BazziteId = "https://bazzite.gg/bazzite";

    /// <summary>
    /// Bazzite: by its own documentation it runs on UEFI only (legacy boot is unsupported) and needs 8 GB of memory and
    /// 50 GB of disk, with 120 GB recommended.
    /// </summary>
    public static bool IsBazzite(GuestConfig guest) => guest.Os == "linux" && string.Equals(guest.OsInfoId, BazziteId, StringComparison.OrdinalIgnoreCase);

    /// <summary>Windows' kernel version for a guest profile (6.1 = Windows 7), or <c>null</c> when the release is not known.</summary>
    public static Version? WindowsVersion(GuestConfig guest)
    {
        var release = guest.Release.Trim().ToLowerInvariant().Replace(" ", "", StringComparison.Ordinal);
        if (guest.Os == "windows")
        {
            return release switch
            {
                "" => null,
                "11" => new Version(10, 0, 22000),
                "10" => new Version(10, 0),
                "8.1" => new Version(6, 3),
                "8" => new Version(6, 2),
                "7" => new Version(6, 1),
                "vista" => new Version(6, 0),
                "xp" => new Version(5, 1),
                // Everything else osinfo-db files under Windows is older still (2000, NT 4, 95, 98, Me, 3.1…).
                _ => new Version(4, 0),
            };
        }

        if (guest.Os != "windows-server") return null;
        return release switch
        {
            "" => null,
            "2k12r2" or "2012r2" => new Version(6, 3),
            "2k12" or "2012" => new Version(6, 2),
            "2k8r2" or "2008r2" => new Version(6, 1),
            "2k8" or "2008" => new Version(6, 0),
            "2k3" or "2k3r2" or "2003" or "2003r2" => new Version(5, 2),
            "2k" or "2000" => new Version(5, 0),
            _ when release.StartsWith("nt", StringComparison.Ordinal) => new Version(4, 0),
            _ => new Version(10, 0),
        };
    }

    /// <summary>What <paramref name="guest"/>'s Setup can use, whatever computer it runs on.</summary>
    public static GuestDevices Devices(GuestConfig guest)
    {
        var windows = guest.Os is "windows" or "windows-server";
        var nt = WindowsVersion(guest);
        var current = nt is null || nt.Major >= 10;
        return new GuestDevices(
            InboxDevicesOnly: windows && !current,
            NetworkModel: nt is { Major: < 6 } ? "rtl8139" : "e1000",
            // Setup reads an answer file from Vista on; Easy Install's is written for Windows 7 and newer.
            EasyInstall: !windows || nt is null || nt >= new Version(6, 1),
            GuestToolsInstaller: windows && current,
            Lean: guest.Os == "windows" && current);
    }

    /// <param name="guest">The guest profile.</param>
    /// <param name="host">This computer.</param>
    /// <param name="displayName">How the system is named to the person ("Windows 7").</param>
    /// <param name="architecture">The installer disc's processor architecture when known ("amd64", "x86").</param>
    /// <summary>The firmware for <paramref name="guest"/> on <paramref name="host"/>, with the reason.</summary>
    public static FirmwareAdvice Firmware(GuestConfig guest, HostCapabilities host, string? displayName = null, string? architecture = null)
    {
        var name = displayName is { Length: > 0 } ? displayName : guest.Os;
        var hasUefi = FirmwareLocator.Find(host.FirmwareFiles, false) is not null;
        var hasSecureBoot = FirmwareLocator.Find(host.FirmwareFiles, true) is not null;
        const string missing = "This computer has no UEFI firmware for virtual machines installed; the host check names the package that adds it.";
        var nt = WindowsVersion(guest);

        if (guest.Os == "windows" && guest.Release == "11")
        {
            return new FirmwareAdvice(FirmwareKind.Uefi, hasSecureBoot, true,
                hasSecureBoot
                    ? "Windows 11 requires UEFI firmware with Secure Boot and a TPM; all three are set. Setup on current Windows 11 discs stops without Secure Boot."
                    : "Windows 11 requires UEFI firmware, Secure Boot and a TPM. This computer has no Secure Boot firmware build, so current Windows 11 discs may refuse to install; the doctor names the package that adds it.",
                BiosProblem: "Windows 11 does not install on BIOS firmware.");
        }

        if (guest.Os == "macos")
            return new FirmwareAdvice(FirmwareKind.Uefi, false, false, "macOS only starts with UEFI firmware.", BiosProblem: "macOS does not start on BIOS firmware.");

        if (IsBazzite(guest))
        {
            return new FirmwareAdvice(FirmwareKind.Uefi, false, false,
                hasUefi ? "Bazzite runs on UEFI firmware only; its makers do not support the old BIOS." : $"Bazzite runs on UEFI firmware only. {missing}",
                BiosProblem: "Bazzite does not support BIOS firmware: its installer stops there. Choose UEFI.");
        }

        if (guest.Os is "windows" or "windows-server")
        {
            if (nt is { Major: < 6 })
            {
                return new FirmwareAdvice(FirmwareKind.Bios, false, false,
                    $"{name} only starts on the classic BIOS firmware; it has no UEFI support.",
                    UefiProblem: $"{name} cannot start on UEFI firmware.");
            }

            if (architecture is { Length: > 0 } arch && arch.Contains("86", StringComparison.Ordinal) && !arch.Contains("64", StringComparison.Ordinal))
            {
                return new FirmwareAdvice(FirmwareKind.Bios, false, false,
                    $"This disc holds 32-bit {name}. The UEFI firmware for virtual machines is 64-bit and cannot start a 32-bit Windows, so BIOS is used.",
                    UefiProblem: "A 32-bit Windows cannot start on this 64-bit UEFI firmware.");
            }

            if (nt is { Major: 6, Minor: < 2 })
            {
                return new FirmwareAdvice(FirmwareKind.Bios, false, false,
                    $"{name} was made for BIOS computers, so BIOS is the firmware it installs and runs on dependably.",
                    UefiProblem: $"{name} was made for BIOS computers. On UEFI firmware it can stop while starting, because it relies on video services of the old BIOS.");
            }
        }

        var modern = guest.Os is "windows" or "windows-server" or "linux" or "freebsd";
        if (!modern) return new FirmwareAdvice(FirmwareKind.Bios, false, false, "This system starts with the classic BIOS firmware.");
        return hasUefi
            ? new FirmwareAdvice(FirmwareKind.Uefi, false, false, "UEFI is the modern firmware every current system expects.")
            : new FirmwareAdvice(FirmwareKind.Bios, false, false, $"{missing} {name} also starts with BIOS, so BIOS is used.", UefiProblem: missing);
    }
}
