using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Styling;
using Avalonia.VisualTree;
using VmQontrol.App.ViewModels;
using VmQontrol.App.Views;
using VmQontrol.Core;
using VmQontrol.Core.Install;
using VmQontrol.Core.Machines;
using VmQontrol.Core.Media;
using VmQontrol.Core.Runtime;

namespace VmQontrol.Tests;

/// <summary>
/// Systems osinfo-db has no entry for are named by their disc's label or file name, and a system that states its own
/// needs is given them: Bazzite runs on UEFI only and asks for 8 GB of memory and 50 GB of disk.
/// </summary>
public sealed class KnownDiscTests
{
    [Theory]
    [InlineData("Bazzite-Live", "disc.iso", "Bazzite")]
    [InlineData("bazzite-x86_64-stable", "disc.iso", "Bazzite")]
    [InlineData("CDROM", "/home/someone/Downloads/bazzite-gnome-stable-live-amd64.iso", "Bazzite")]
    [InlineData("OMARCHY_202612", "disc.iso", "Omarchy")]
    public void A_disc_is_named_by_its_label_or_its_file_name(string label, string file, string name) =>
        Assert.Equal(name, KnownDiscs.Identify(label, file)?.Name);

    [Theory]
    [InlineData("Fedora-WS-Live-45", "Fedora-Workstation-Live-45.iso")]
    [InlineData("CDROM", "disc.iso")]
    [InlineData("", "")]
    public void A_disc_that_is_none_of_them_is_left_to_the_other_rules(string label, string file) => Assert.Null(KnownDiscs.Identify(label, file));

    [Fact]
    public void Bazzite_gets_UEFI_and_its_own_sizes_and_BIOS_is_warned_against()
    {
        var bazzite = KnownDiscs.Identify("Bazzite-Live", "disc.iso")!.Guest;
        Assert.True(GuestHardware.IsBazzite(bazzite));
        var host = RecordedHost.Load();
        var advice = GuestHardware.Firmware(bazzite, host, "Bazzite");
        Assert.Equal(FirmwareKind.Uefi, advice.Kind);
        Assert.Contains("UEFI firmware only", advice.Reason, StringComparison.Ordinal);
        Assert.Contains("does not support BIOS", advice.ProblemWith(FirmwareKind.Bios), StringComparison.Ordinal);
        // No way around it: a computer without the UEFI firmware installed is still told UEFI, and what is missing.
        var bare = GuestHardware.Firmware(bazzite, host with { FirmwareFiles = new HashSet<string>() }, "Bazzite");
        Assert.Equal(FirmwareKind.Uefi, bare.Kind);
        Assert.Contains("no UEFI firmware", bare.Reason, StringComparison.Ordinal);

        var sizes = Recommendations.For(bazzite, null, host, "Bazzite");
        Assert.Equal((120L, 50L), (sizes.DiskGiB.Value, sizes.DiskGiB.Minimum));
        Assert.Equal(8192L, sizes.MemoryMiB.Minimum);
        Assert.True(sizes.MemoryMiB.Value >= 8192);
        // The control: another Linux keeps the general sizes and may start on either firmware.
        var other = new GuestConfig { Os = "linux" };
        Assert.Equal(32L, Recommendations.For(other, null, host, "Linux").DiskGiB.Value);
        Assert.Null(GuestHardware.Firmware(other, host, "Linux").ProblemWith(FirmwareKind.Bios));
        Assert.Contains("rpm-ostree", GuestTools.Advise(bazzite).Command, StringComparison.Ordinal);
    }

    /// <summary>A real Bazzite live disc, when one is at hand (VMQONTROL_BAZZITE_ISO=path; never committed).</summary>
    [Trait("Tier", "Integration")]
    [Fact]
    public void A_real_Bazzite_live_disc_is_recognized_and_not_offered_Easy_Install()
    {
        var iso = Environment.GetEnvironmentVariable("VMQONTROL_BAZZITE_ISO");
        Assert.SkipWhen(iso is not { Length: > 0 } || !File.Exists(iso), "No Bazzite disc was named in VMQONTROL_BAZZITE_ISO.");
        var volume = IsoVolume.Read(iso!)!;
        // By the label alone: the file's name is not given.
        Assert.Equal("Bazzite", KnownDiscs.Identify(volume.VolumeId, "disc.iso")?.Name);
        Assert.Equal(LinuxInstaller.None, LinuxEasyInstall.Detect(iso!));
    }

    /// <summary>
    /// The person's path: a Bazzite disc is chosen in the wizard. The disc line names Bazzite, the hardware page starts
    /// on UEFI marked as recommended with Bazzite's sizes, and choosing BIOS says what goes wrong.
    /// </summary>
    [Trait("Tier", "Window")]
    [Fact]
    public async Task The_wizard_names_Bazzite_gives_it_UEFI_and_its_sizes_and_warns_against_BIOS()
    {
        using var profile = new TestProfile("wizard-bazzite");
        Directory.CreateDirectory(profile.Paths.DefaultLibrary);
        var iso = Path.Combine(profile.Root, "installer.iso");
        IsoWriter.Write(iso, "Bazzite-Live", new Dictionary<string, byte[]> { ["README"] = "x"u8.ToArray() }, keepLabelCase: true);
        var seen = await Ui.Run(() =>
        {
            var shell = new ShellViewModel(profile.Paths, AppSettings.Load(profile.Paths)) { WatchUsb = false };
            var window = new MainWindow { DataContext = shell, Width = 1320, Height = 900 };
            Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            window.Show();
            _ = shell.StartAsync();
            Ui.PumpUntil(() => shell.Welcome.Checked, "the host check");
            Ui.Click(window, window.GetLogicalDescendants().OfType<Button>().First(b => b.Name == "NewMachine"));
            Ui.PumpUntil(() => shell.Wizard is not null, "the wizard");
            var wizard = shell.Wizard!;
            var view = window.GetVisualDescendants().OfType<NewMachineView>().Single();
            T Named<T>(string name) where T : Control => view.GetLogicalDescendants().OfType<T>().First(c => c.Name == name);
            _ = wizard.UseIsoAsync(iso);
            Ui.PumpUntil(() => wizard.IsoOk && wizard.MemoryReason.Length > 0, "the disc to be read", 20);
            Ui.Pump(0.3);
            var discLine = Named<TextBlock>("IsoSummary").Text;
            Ui.Capture(window, "s18", "bazzite-0-installer");
            Ui.Click(window, Named<Button>("Next"));
            Ui.PumpUntil(() => wizard.Step == 1, "the system page");
            Ui.Pump(0.2);
            var system = Named<TextBlock>("GuestLabel").Text;
            for (var guard = 0; wizard.Step < 4 && guard < 5; guard++)
            {
                Ui.Click(window, Named<Button>("Next"));
                Ui.Pump(0.2);
            }

            var uefi = (Named<RadioButton>("FirmwareUefi").Content as string, Named<RadioButton>("FirmwareUefi").IsChecked == true);
            var reason = Named<TextBlock>("FirmwareReason").Text;
            var sizes = (wizard.DiskGb, wizard.DiskMinimumGb, wizard.MemoryMinimumGb);
            var easyInstallOffered = wizard.EasyInstallPossible;
            Ui.Click(window, Named<RadioButton>("FirmwareBios"));
            Ui.Pump(0.3);
            var warning = Named<TextBlock>("FirmwareWarning");
            var shown = warning.IsEffectivelyVisible ? warning.Text : null;
            Ui.Capture(window, "s18", "bazzite-4-hardware-bios-chosen-dark");
            Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            Ui.Pump(0.3);
            Ui.Capture(window, "s18", "bazzite-4-hardware-bios-chosen-light");
            Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            window.Close();
            return (discLine, system, uefi, reason, sizes, easyInstallOffered, shown, name: wizard.Name);
        });

        Assert.StartsWith("Bazzite", seen.discLine, StringComparison.Ordinal);
        Assert.Equal("Bazzite", seen.system);
        Assert.Equal("Bazzite", seen.name);
        Assert.Contains("UEFI firmware only", seen.reason, StringComparison.Ordinal);
        Assert.True(seen.uefi.Item2);
        Assert.Equal((120m, 50m, 8m), seen.sizes);
        Assert.False(seen.easyInstallOffered);
        Assert.Contains("does not support BIOS", seen.shown, StringComparison.Ordinal);
    }
}
