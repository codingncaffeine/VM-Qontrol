using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Styling;
using Avalonia.VisualTree;
using VmQontrol.App.ViewModels;
using VmQontrol.App.Views;
using VmQontrol.Core;
using VmQontrol.Core.Machines;

namespace VmQontrol.Tests;

/// <summary>
/// A machine's Settings say which firmware its system installs on and warn when the one chosen is the other.
/// </summary>
public sealed class SettingsFirmwareAdviceTests
{
    private static T Named<T>(Control root, string name) where T : Control =>
        root.GetLogicalDescendants().OfType<T>().FirstOrDefault(c => c.Name == name) ?? throw new InvalidOperationException($"no {typeof(T).Name} named {name}");

    private static void Make(TestProfile profile, string name, GuestConfig guest, FirmwareKind firmware)
    {
        var dir = Path.Combine(profile.Paths.DefaultLibrary, name);
        Directory.CreateDirectory(dir);
        MachineStore.Save(new MachineConfig
        {
            Name = name,
            Guest = guest,
            Firmware = new FirmwareConfig { Kind = firmware },
            Disks = [new DiskConfig { File = "disk0.qcow2", SizeGiB = 20 }],
        }, Path.Combine(dir, MachineStore.FileName));
    }

    private static (MainWindow Window, SettingsViewModel Settings, SettingsView View) OpenSettings(TestProfile profile)
    {
        var shell = new ShellViewModel(profile.Paths, AppSettings.Load(profile.Paths)) { WatchUsb = false };
        var window = new MainWindow { DataContext = shell, Width = 1320, Height = 900 };
        Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        window.Show();
        _ = shell.StartAsync();
        Ui.PumpUntil(() => shell.Machines.Count == 1, "the library");
        Ui.Click(window, Named<ListBox>(window, "Library").GetVisualDescendants().OfType<ListBoxItem>().First());
        Ui.PumpUntil(() => shell.Selected is not null, "the machine page");
        Ui.Pump(0.3);
        Ui.Click(window, Named<Button>(window.GetVisualDescendants().OfType<MachineView>().Single(), "OpenSettings"));
        Ui.PumpUntil(() => shell.SettingsPage is not null, "the settings", 15);
        return (window, shell.SettingsPage!, window.GetVisualDescendants().OfType<SettingsView>().Single());
    }

    [Trait("Tier", "Window")]
    [Fact]
    public async Task A_Windows_7_machine_on_UEFI_is_told_BIOS_is_recommended_and_what_goes_wrong()
    {
        using var profile = new TestProfile("settings-firmware");
        Make(profile, "Seven", new GuestConfig { Os = "windows", Release = "7" }, FirmwareKind.Uefi);
        var seen = await Ui.Run(() =>
        {
            var (window, settings, view) = OpenSettings(profile);
            Ui.Click(window, Named<ListBox>(view, "Sections").GetVisualDescendants().OfType<ListBoxItem>().First(i => (i.DataContext as SettingsSection)?.Key == "firmware"));
            Ui.Pump(0.4);
            var advice = Named<TextBlock>(view, "FirmwareAdvice");
            var warning = Named<TextBlock>(view, "FirmwareWarning");
            var onUefi = (advice.IsEffectivelyVisible ? advice.Text : null, warning.IsEffectivelyVisible ? warning.Text : null);
            Ui.Capture(window, "s17", "settings-firmware-advice-dark");
            Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            Ui.Pump(0.3);
            Ui.Capture(window, "s17", "settings-firmware-advice-light");
            Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            // Take the advice: the warning goes.
            Ui.Click(window, Named<ToggleSwitch>(view, "UefiSwitch"));
            Ui.PumpUntil(() => !settings.Uefi, "BIOS chosen");
            Ui.Pump(0.2);
            var warningOnBios = warning.IsEffectivelyVisible;
            var saved = settings.Build();
            window.Close();
            return (onUefi, warningOnBios, saved);
        });

        Assert.StartsWith("Recommended for Windows 7: BIOS.", seen.onUefi.Item1, StringComparison.Ordinal);
        Assert.Contains("can stop while starting", seen.onUefi.Item2, StringComparison.Ordinal);
        Assert.False(seen.warningOnBios);
        Assert.Equal(FirmwareKind.Bios, seen.saved.Firmware.Kind);
        Assert.Equal("7", seen.saved.Guest.Release);
    }
}
