using System.Buffers.Binary;
using System.Text;
using System.Xml;
using VmQontrol.Core.Install;
using VmQontrol.Core.Machines;
using VmQontrol.Core.Media;

namespace VmQontrol.Tests;

/// <summary>
/// A Windows older than 10 is given hardware its own Setup can use (GuestHardware): BIOS firmware, a SATA disk and an
/// Intel network adapter, an answer file in its own schema, the edition its disc was made for and that disc's own key.
/// </summary>
public sealed class OlderWindowsTests
{
    private static GuestConfig Windows(string release) => new() { Os = "windows", Release = release };

    private static XmlNamespaceManager Ns(XmlDocument doc)
    {
        var ns = new XmlNamespaceManager(doc.NameTable);
        ns.AddNamespace("u", "urn:schemas-microsoft-com:unattend");
        return ns;
    }

    private static XmlDocument Parse(string xml)
    {
        var doc = new XmlDocument();
        doc.LoadXml(xml);
        return doc;
    }

    [Theory]
    [InlineData("windows", "7", FirmwareKind.Bios, false)]
    [InlineData("windows", "vista", FirmwareKind.Bios, false)]
    [InlineData("windows", "xp", FirmwareKind.Bios, false)]
    [InlineData("windows-server", "2008r2", FirmwareKind.Bios, false)]
    [InlineData("windows", "8.1", FirmwareKind.Uefi, false)]
    [InlineData("windows", "10", FirmwareKind.Uefi, false)]
    [InlineData("windows", "11", FirmwareKind.Uefi, true)]
    [InlineData("windows-server", "2022", FirmwareKind.Uefi, false)]
    [InlineData("linux", "", FirmwareKind.Uefi, false)]
    [InlineData("macos", "sonoma", FirmwareKind.Uefi, false)]
    [InlineData("freedos", "", FirmwareKind.Bios, false)]
    public void Each_system_is_recommended_the_firmware_it_installs_on(string os, string release, FirmwareKind kind, bool tpm)
    {
        var advice = GuestHardware.Firmware(new GuestConfig { Os = os, Release = release }, RecordedHost.Load(), "The system");
        Assert.Equal(kind, advice.Kind);
        Assert.Equal(tpm, advice.Tpm);
        Assert.NotEmpty(advice.Reason);
        // The recommended kind never carries a warning.
        Assert.Null(advice.ProblemWith(kind));
    }

    [Fact]
    public void Choosing_against_the_recommendation_says_what_goes_wrong_where_something_does()
    {
        var host = RecordedHost.Load();
        var seven = GuestHardware.Firmware(Windows("7"), host, "Windows 7");
        Assert.Contains("Windows 7", seven.Reason, StringComparison.Ordinal);
        Assert.Contains("BIOS computers", seven.ProblemWith(FirmwareKind.Uefi), StringComparison.Ordinal);
        Assert.Contains("BIOS", GuestHardware.Firmware(Windows("11"), host).ProblemWith(FirmwareKind.Bios), StringComparison.Ordinal);
        // Windows 10 starts on either: no warning for BIOS (the control for the two above).
        Assert.Null(GuestHardware.Firmware(Windows("10"), host).ProblemWith(FirmwareKind.Bios));
    }

    [Fact]
    public void A_32_bit_Windows_disc_gets_BIOS_because_the_64_bit_firmware_cannot_start_it()
    {
        var host = RecordedHost.Load();
        var advice = GuestHardware.Firmware(Windows("10"), host, "Windows 10", "x86");
        Assert.Equal(FirmwareKind.Bios, advice.Kind);
        Assert.Contains("32-bit", advice.Reason, StringComparison.Ordinal);
        Assert.NotNull(advice.ProblemWith(FirmwareKind.Uefi));
        Assert.Equal(FirmwareKind.Uefi, GuestHardware.Firmware(Windows("10"), host, "Windows 10", "amd64").Kind);
    }

    [Fact]
    public void A_computer_without_UEFI_firmware_installed_is_recommended_BIOS_where_the_system_allows_it()
    {
        var bare = RecordedHost.Load() with { FirmwareFiles = new HashSet<string>() };
        var ten = GuestHardware.Firmware(Windows("10"), bare, "Windows 10");
        Assert.Equal(FirmwareKind.Bios, ten.Kind);
        Assert.Contains("no UEFI firmware", ten.Reason, StringComparison.Ordinal);
        Assert.NotNull(ten.ProblemWith(FirmwareKind.Uefi));
        // Windows 11 has no choice: it stays on UEFI and the reason says what is missing.
        var eleven = GuestHardware.Firmware(Windows("11"), bare, "Windows 11");
        Assert.Equal(FirmwareKind.Uefi, eleven.Kind);
        Assert.False(eleven.SecureBoot);
    }

    [Fact]
    public void What_Setup_can_use_follows_the_Windows_release()
    {
        var seven = GuestHardware.Devices(Windows("7"));
        Assert.True(seven is { InboxDevicesOnly: true, NetworkModel: "e1000", EasyInstall: true, GuestToolsInstaller: false, Lean: false });
        var xp = GuestHardware.Devices(Windows("xp"));
        Assert.True(xp is { InboxDevicesOnly: true, NetworkModel: "rtl8139", EasyInstall: false });
        Assert.False(GuestHardware.Devices(Windows("vista")).EasyInstall);
        var ten = GuestHardware.Devices(Windows("10"));
        Assert.True(ten is { InboxDevicesOnly: false, EasyInstall: true, GuestToolsInstaller: true, Lean: true });
        // A Windows whose release is not known is treated as current, as before.
        Assert.False(GuestHardware.Devices(Windows("")).InboxDevicesOnly);
        Assert.False(GuestHardware.Devices(new GuestConfig { Os = "linux" }).InboxDevicesOnly);
    }

    private static List<string> Launch(MachineConfig m, bool diskUsed) =>
        [.. VmQontrol.Core.Qemu.QemuCommandBuilder.Build(m, new VmQontrol.Core.Qemu.LaunchContext
        {
            Host = RecordedHost.Load(),
            MachineDirectory = "/vms/m",
            Runtime = new VmQontrol.Core.Qemu.RuntimePaths("/run/vmq/m"),
            Headless = true,
            SystemDiskUsed = diskUsed,
            FileExists = _ => true,
            FirmwareFormat = _ => "raw",
        }).Args];

    /// <summary>
    /// On BIOS firmware the disk is on the classic IDE controller. It has the first place there while Windows installs
    /// and afterward, so the installed Windows never meets its disk in a new place (Windows 7 asks for a restart when it does).
    /// </summary>
    [Fact]
    public void A_BIOS_Windows_machines_disk_keeps_one_IDE_place_through_the_install()
    {
        var seven = new MachineConfig
        {
            Name = "Seven",
            Guest = Windows("7"),
            Firmware = new FirmwareConfig { Kind = FirmwareKind.Bios },
            Disks = [new DiskConfig { File = "disk0.qcow2", Bus = DiskBus.Sata }],
            Nics = [new NicConfig { Model = "e1000" }],
            Media = [new MediaConfig { Role = MediaRole.Installer, File = "seven.iso", Connect = Connect.UntilInstalled },
                     new MediaConfig { Role = MediaRole.Unattended, File = "unattended.iso", Connect = Connect.UntilInstalled }],
        };
        var installing = Launch(seven, diskUsed: false);
        Assert.Contains("ide-hd,bus=ide.0,unit=0,drive=SystemDisk", installing);
        Assert.Contains("media=cdrom,index=2,file=/vms/m/seven.iso", installing);
        Assert.Contains("media=cdrom,index=3,file=/vms/m/unattended.iso", installing);
        var installed = Launch(seven, diskUsed: true);
        Assert.Contains("ide-hd,bus=ide.0,unit=0,drive=SystemDisk", installed);
        Assert.DoesNotContain(installed, a => a.Contains("seven.iso", StringComparison.Ordinal));

        // The controls: a UEFI machine (another controller) and a machine brought in from quickemu keep QEMU's own order.
        var uefi = Launch(seven with { Guest = Windows("10"), Firmware = new FirmwareConfig { Kind = FirmwareKind.Uefi } }, diskUsed: false);
        Assert.Contains("ide-hd,drive=SystemDisk", uefi);
        Assert.Contains("media=cdrom,index=0,file=/vms/m/seven.iso", uefi);
        var linux = Launch(seven with { Guest = new GuestConfig { Os = "linux" } }, diskUsed: false);
        Assert.Contains("ide-hd,drive=SystemDisk", linux);
    }

    /// <summary>
    /// Devices handed over while the machine runs go on a controller Windows 7 has a driver for: USB 2 with its USB 1
    /// companions on one bus named as the app expects. The control: Windows 10 keeps the USB 3 controller.
    /// </summary>
    [Fact]
    public void Windows_7_gets_a_hand_over_USB_controller_it_has_a_driver_for()
    {
        var seven = new MachineConfig { Name = "Seven", Guest = Windows("7"), Firmware = new FirmwareConfig { Kind = FirmwareKind.Bios }, Disks = [new DiskConfig { File = "disk0.qcow2", Bus = DiskBus.Sata }] };
        var args = Launch(seven, diskUsed: true);
        Assert.Contains("ich9-usb-ehci1,id=hostpass", args);
        Assert.Equal(3, args.Count(a => a.StartsWith("ich9-usb-uhci", StringComparison.Ordinal) && a.Contains("masterbus=hostpass.0", StringComparison.Ordinal)));
        Assert.DoesNotContain(args, a => a.Contains("xhci", StringComparison.Ordinal));
        var ten = Launch(seven with { Guest = Windows("10") }, diskUsed: true);
        Assert.Contains("qemu-xhci,id=hostpass", ten);
        Assert.DoesNotContain(ten, a => a.StartsWith("ich9-usb", StringComparison.Ordinal));
    }

    [Fact]
    public void The_guest_tools_installer_is_only_advised_where_it_runs()
    {
        var seven = VmQontrol.Core.Runtime.GuestTools.Advise(Windows("7"));
        Assert.Empty(seven.Steps);
        Assert.False(seven.NeedsDriversDisc);
        Assert.Contains("Windows 10 and newer", seven.Summary, StringComparison.Ordinal);
        var ten = VmQontrol.Core.Runtime.GuestTools.Advise(Windows("10"));
        Assert.NotEmpty(ten.Steps);
        Assert.True(ten.NeedsDriversDisc);
    }

    [Fact]
    public void The_Windows_7_answer_file_keeps_to_its_own_schema()
    {
        var choices = new WindowsInstallChoices { UserName = "Ann", ComputerName = "LAB", Uefi = false, VirtioDrivers = false, EditionIndex = 4, DiscKey = "AAAAA-BBBBB-CCCCC-DDDDD-EEEEE", Lean = true };
        var xml = WindowsAnswerFile.Build(choices, Windows("7"));
        var doc = Parse(xml);
        var ns = Ns(doc);
        // Settings Windows 8 added stop Windows 7's Setup: none of them is written.
        foreach (var later in new[] { "HideOnlineAccountScreens", "HideOEMRegistrationScreen", "SkipMachineOOBE", "SkipUserOOBE" })
            Assert.DoesNotContain(later, xml, StringComparison.Ordinal);
        Assert.Equal("Home", doc.SelectSingleNode("//u:OOBE/u:NetworkLocation", ns)!.InnerText);
        Assert.Equal("AAAAA-BBBBB-CCCCC-DDDDD-EEEEE", doc.SelectSingleNode("//u:UserData/u:ProductKey/u:Key", ns)!.InnerText);
        Assert.Equal("4", doc.SelectSingleNode("//u:InstallFrom/u:MetaData/u:Value", ns)!.InnerText);
        Assert.Null(doc.SelectSingleNode("//u:PathAndCredentials", ns));
        var firstLogon = doc.SelectSingleNode("//u:FirstLogonCommands", ns)!.InnerText;
        // PowerShell 2 has no Get-CimInstance, and the guest tools installer does not run on Windows 7.
        Assert.Contains("gwmi Win32_SerialPort", firstLogon, StringComparison.Ordinal);
        Assert.Contains(InstallSignal.Marker, firstLogon, StringComparison.Ordinal);
        // Windows 7 leaves out, without a word, any first-logon command longer than 259 characters: every one written fits.
        Assert.All(doc.SelectNodes("//u:FirstLogonCommands//u:CommandLine", ns)!.Cast<XmlNode>(), n => Assert.True(n.InnerText.Length <= 259, $"{n.InnerText.Length} characters"));
        Assert.True(InstallSignal.WindowsCommandPowerShell2.Length <= InstallSignal.Windows7CommandLimit);
        // And a command handed in that does not fit is refused rather than silently never run.
        Assert.Throws<InvalidOperationException>(() => WindowsAnswerFile.Build(choices with { FirstLogonCommands = [new string('x', 260)] }, Windows("7")));
        Assert.Contains(new string('x', 260), WindowsAnswerFile.Build(choices with { FirstLogonCommands = [new string('x', 260)] }, Windows("10")), StringComparison.Ordinal);
        Assert.DoesNotContain("Get-CimInstance", firstLogon, StringComparison.Ordinal);
        Assert.DoesNotContain("virtio-win-guest-tools", firstLogon, StringComparison.Ordinal);
        Assert.DoesNotContain(WindowsLean.ScriptName, xml, StringComparison.Ordinal);
        // The control: Windows 10's file still carries its own settings.
        var ten = WindowsAnswerFile.Build(choices, Windows("10"));
        Assert.Contains("HideOnlineAccountScreens", ten, StringComparison.Ordinal);
        Assert.Contains("Get-CimInstance", ten, StringComparison.Ordinal);
        Assert.DoesNotContain("NetworkLocation", ten, StringComparison.Ordinal);
    }

    [Fact]
    public void The_key_is_the_persons_then_the_published_setup_key_then_the_discs_own()
    {
        var seven = new WindowsInstallChoices { UserName = "a", ComputerName = "b", EditionName = "Windows 7 ULTIMATE", DiscKey = "AAAAA-BBBBB-CCCCC-DDDDD-EEEEE" };
        Assert.Equal("AAAAA-BBBBB-CCCCC-DDDDD-EEEEE", WindowsAnswerFile.KeyFor(seven));
        Assert.Equal("11111-22222-33333-44444-55555", WindowsAnswerFile.KeyFor(seven with { ProductKey = " 11111-22222-33333-44444-55555 " }));
        // Windows 10 Pro keeps its proven setup key even when a disc key is at hand.
        var pro = new WindowsInstallChoices { UserName = "a", ComputerName = "b", EditionName = "Windows 10 Pro", DiscKey = "AAAAA-BBBBB-CCCCC-DDDDD-EEEEE" };
        Assert.Equal(WindowsSetupKeys.For("Windows 10 Pro", consumerDisc: true), WindowsAnswerFile.KeyFor(pro));
        // No key anywhere: Setup is told not to ask rather than handed an empty one.
        var none = Parse(WindowsAnswerFile.Build(new WindowsInstallChoices { UserName = "a", ComputerName = "b", EditionName = "Windows 7 ULTIMATE" }, Windows("7")));
        Assert.Null(none.SelectSingleNode("//u:UserData/u:ProductKey/u:Key", Ns(none)));
        Assert.Equal("Never", none.SelectSingleNode("//u:UserData/u:ProductKey/u:WillShowUI", Ns(none))!.InnerText);
    }

    [Fact]
    public void A_32_bit_disc_gets_32_bit_components()
    {
        var xml = WindowsAnswerFile.Build(new WindowsInstallChoices { UserName = "a", ComputerName = "b", Architecture = "x86" }, Windows("10"));
        Assert.Contains("processorArchitecture=\"x86\"", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("processorArchitecture=\"amd64\"", xml, StringComparison.Ordinal);
        Assert.Contains(@"\viostor\w10\x86", xml, StringComparison.Ordinal);
    }

    /// <summary>A disc as a table of files: the build information, the edition marker, the default keys and a small image catalog.</summary>
    private static WindowsMediaInfo? Disc(string? marker, string? keys, string catalog = SevenCatalog)
    {
        var xml = Encoding.Unicode.GetBytes(catalog);
        var wim = new byte[208 + xml.Length];
        "MSWIM"u8.CopyTo(wim);
        BinaryPrimitives.WriteUInt64LittleEndian(wim.AsSpan(72), (ulong)xml.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(wim.AsSpan(80), 208);
        xml.CopyTo(wim, 208);
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["sources/idwbinfo.txt"] = "[BUILDINFO]\r\nBuildArch=amd64\r\nBuildBranch=win7sp1_rtm\r\n"u8.ToArray(),
            ["sources/install.wim"] = wim,
        };
        if (marker is not null) files["sources/ei.cfg"] = Encoding.ASCII.GetBytes(marker);
        if (keys is not null) files["sources/product.ini"] = Encoding.ASCII.GetBytes(keys);
        return WindowsMedia.Inspect(
            (path, limit) => files.TryGetValue(path, out var bytes) ? bytes[..Math.Min(limit, bytes.Length)] : null,
            (path, offset, count) => files.TryGetValue(path, out var bytes) && offset + count <= bytes.Length ? bytes.AsSpan((int)offset, count).ToArray() : null);
    }

    private const string SevenCatalog = """
        <WIM><IMAGE INDEX="1"><NAME>Windows 7 HOMEBASIC</NAME><DISPLAYNAME>Windows 7 Home Basic</DISPLAYNAME><WINDOWS><EDITIONID>HomeBasic</EDITIONID><VERSION><BUILD>7601</BUILD></VERSION></WINDOWS></IMAGE>
        <IMAGE INDEX="3"><NAME>Windows 7 PROFESSIONAL</NAME><DISPLAYNAME>Windows 7 Professional</DISPLAYNAME><WINDOWS><EDITIONID>Professional</EDITIONID><VERSION><BUILD>7601</BUILD></VERSION></WINDOWS></IMAGE>
        <IMAGE INDEX="4"><NAME>Windows 7 ULTIMATE</NAME><DISPLAYNAME>Windows 7 Ultimate</DISPLAYNAME><WINDOWS><EDITIONID>Ultimate</EDITIONID><VERSION><BUILD>7601</BUILD></VERSION></WINDOWS></IMAGE></WIM>
        """;

    private const string Keys = "[cmi]\r\nUseVistaRtmKeys=true\r\nHomeBasic=AAAAA-AAAAA-AAAAA-AAAAA-AAAAA\r\nUltimate=BBBBB-BBBBB-BBBBB-BBBBB-BBBBB\r\ngvlkProfessional=CCCCC-CCCCC-CCCCC-CCCCC-CCCCC\r\nProfessional=DDDDD-DDDDD-DDDDD-DDDDD-DDDDD\r\nBroken=NOT-A-KEY\r\n";

    [Fact]
    public void A_disc_names_the_edition_it_was_made_for_and_its_own_keys()
    {
        var disc = Disc("[EditionID]\r\nUltimate\r\n[Channel]\r\nRetail\r\n[VL]\r\n0\r\n", Keys)!;
        Assert.Equal("7", disc.Release);
        Assert.Equal("Ultimate", disc.DefaultEditionId);
        Assert.False(disc.VolumeChannel);
        // The edition list starts on the disc's own edition, not on the first one (Home Basic).
        Assert.Equal((4, "Windows 7 Ultimate"), (disc.DefaultEdition!.Index, disc.DefaultEdition.DisplayName));
        Assert.Equal("BBBBB-BBBBB-BBBBB-BBBBB-BBBBB", disc.DiscKeyFor("Ultimate"));
        Assert.Equal("AAAAA-AAAAA-AAAAA-AAAAA-AAAAA", disc.DiscKeyFor("homebasic"));
        // A retail disc uses the retail default even where a volume key is listed; lines that are not keys are left out.
        Assert.Equal("DDDDD-DDDDD-DDDDD-DDDDD-DDDDD", disc.DiscKeyFor("Professional"));
        Assert.Equal("", disc.DiscKeyFor("Enterprise"));
        Assert.False(disc.DiscKeys.ContainsKey("Broken"));
        Assert.False(disc.DiscKeys.ContainsKey("UseVistaRtmKeys"));
    }

    [Fact]
    public void A_volume_disc_uses_its_volume_key_and_a_disc_that_says_nothing_starts_on_the_first_edition()
    {
        var volume = Disc("[EditionID]\r\nProfessional\r\n[Channel]\r\nVolume\r\n[VL]\r\n1\r\n", Keys)!;
        Assert.True(volume.VolumeChannel);
        Assert.Equal("CCCCC-CCCCC-CCCCC-CCCCC-CCCCC", volume.DiscKeyFor("Professional"));
        Assert.Equal(3, volume.DefaultEdition!.Index);
        var silent = Disc(null, null)!;
        Assert.Equal("", silent.DefaultEditionId);
        Assert.Equal(1, silent.DefaultEdition!.Index);
        Assert.Equal("", silent.DiscKeyFor("Ultimate"));
        // An edition the disc names but does not hold falls back as well.
        Assert.Equal(1, Disc("[EditionID]\r\nEnterprise\r\n", null)!.DefaultEdition!.Index);
    }

    /// <summary>
    /// A real Windows 7 disc, when one is at hand (VMQONTROL_WINDOWS7_ISO=path; never committed): read through the UDF
    /// reader, it names the edition it was made for and carries a default key for every edition it holds.
    /// </summary>
    [Trait("Tier", "Integration")]
    [Fact]
    public void A_real_Windows_7_disc_names_its_edition_and_carries_a_key_for_each()
    {
        var iso = Environment.GetEnvironmentVariable("VMQONTROL_WINDOWS7_ISO");
        Assert.SkipWhen(iso is not { Length: > 0 } || !File.Exists(iso), "No Windows 7 disc was named in VMQONTROL_WINDOWS7_ISO.");
        var disc = WindowsMedia.Inspect(iso!)!;
        Assert.Equal("7", disc.Release);
        Assert.NotEmpty(disc.DefaultEditionId);
        Assert.Equal(disc.DefaultEditionId, disc.DefaultEdition!.EditionId, ignoreCase: true);
        Assert.True(disc.Editions.Count > 1);
        Assert.All(disc.Editions, e => Assert.Matches("^([A-Z0-9]{5}-){4}[A-Z0-9]{5}$", disc.DiscKeyFor(e.EditionId)));
        var advice = GuestHardware.Firmware(Windows(disc.Release), RecordedHost.Load(), "Windows 7", disc.Architecture);
        Assert.Equal(FirmwareKind.Bios, advice.Kind);
    }

    [Theory]
    [InlineData(6002, "vista")]
    [InlineData(7601, "7")]
    [InlineData(9200, "8")]
    [InlineData(9600, "8.1")]
    [InlineData(19045, "10")]
    public void A_build_number_names_its_Windows_release(int build, string release) =>
        Assert.Equal(release, Disc(null, null, $"<WIM><IMAGE INDEX=\"1\"><NAME>Windows</NAME><WINDOWS><VERSION><BUILD>{build}</BUILD></VERSION></WINDOWS></IMAGE></WIM>")!.Release);

    [Fact]
    public void The_factory_makes_a_Windows_7_machine_of_parts_Setup_has_drivers_for_even_with_the_driver_disc_at_hand()
    {
        using var profile = new TestProfile("factory-seven");
        var request = new NewMachineRequest
        {
            Name = "Seven",
            LibraryRoot = profile.Paths.DefaultLibrary,
            Guest = Windows("7"),
            InstallerIso = "/isos/seven.iso",
            DriversIso = "/isos/virtio-win.iso",
            Firmware = FirmwareKind.Bios,
            WindowsEasyInstall = new WindowsInstallChoices { UserName = "Ann", ComputerName = "SEVEN", EditionName = "Windows 7 ULTIMATE", EditionDisplayName = "Windows 7 Ultimate", Lean = true },
        };
        var (m, dir) = MachineFactory.Create(request);
        Assert.Equal(DiskBus.Sata, m.Disks[0].Bus);
        Assert.Equal("e1000", m.Nics[0].Model);
        Assert.DoesNotContain(m.Media, x => x.Role == MediaRole.Drivers);
        Assert.Equal("Windows 7 Ultimate", m.EasyInstall!.System);
        Assert.False(m.EasyInstall.Lean);
        Assert.True(File.Exists(Path.Combine(dir, "unattended.iso")));
        // The control: the same request for Windows 10 keeps the driver disc and the VirtIO disk.
        var (ten, _) = MachineFactory.Create(request with { Name = "Ten", Guest = Windows("10") });
        Assert.Equal(DiskBus.Auto, ten.Disks[0].Bus);
        Assert.Contains(ten.Media, x => x.Role == MediaRole.Drivers);
        // Easy Install does not pretend to answer a Setup that reads no answer file.
        Assert.Throws<InvalidOperationException>(() => MachineFactory.Create(request with { Name = "Old", Guest = Windows("xp") }));
        Assert.False(Directory.Exists(Path.Combine(profile.Paths.DefaultLibrary, "Old")));
    }
}
