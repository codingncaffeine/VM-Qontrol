using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Styling;
using Avalonia.VisualTree;
using VmQontrol.App.ViewModels;
using VmQontrol.App.Views;
using VmQontrol.Core;
using VmQontrol.Core.Install;
using VmQontrol.Core.Machines;
using VmQontrol.Core.Media;

namespace VmQontrol.Tests;

/// <summary>
/// "Change answers…" on the install card: an Easy Install that has not finished starts again from the beginning with a
/// corrected product key, edition, name or password, and what the abandoned attempt wrote is erased.
/// </summary>
public sealed class ChangeAnswersTests
{
    private static GuestConfig Seven => new() { Os = "windows", Release = "7" };

    private static string AnswerFile(string dir)
    {
        using var disc = IsoFiles.Open(Path.Combine(dir, "unattended.iso"))!;
        return Encoding.UTF8.GetString(disc.Read("autounattend.xml")!);
    }

    [Fact]
    public void An_answer_file_gives_back_what_was_entered()
    {
        var choices = new WindowsInstallChoices { UserName = "Ann", Password = "p<&>\"'", ComputerName = "LAB", EditionIndex = 4, ProductKey = "11111-22222-33333-44444-55555", Locale = "de-DE", TimeZone = "W. Europe Standard Time" };
        foreach (var release in new[] { "7", "10", "11" })
        {
            var entered = WindowsAnswerFile.Read(WindowsAnswerFile.Build(choices, release))!;
            Assert.Equal(new WindowsAnswerFile.Entered("Ann", "p<&>\"'", "11111-22222-33333-44444-55555", 4, "de-DE", "W. Europe Standard Time"), entered);
        }

        // Not an answer file of ours, or not XML at all.
        Assert.Null(WindowsAnswerFile.Read("<unattend xmlns=\"urn:schemas-microsoft-com:unattend\" />"));
        Assert.Null(WindowsAnswerFile.Read("kickstart"));
    }

    /// <summary>A Windows 7 machine as VM Qontrol made them before it knew Windows 7: UEFI, a VirtIO disk and the driver disc.</summary>
    private static (MachineConfig Machine, string Dir, string Installer) UnfinishedSeven(TestProfile profile)
    {
        var installer = Path.Combine(profile.Root, "seven.iso");
        File.WriteAllBytes(installer, new byte[4096]);
        var (made, dir) = MachineFactory.Create(new NewMachineRequest
        {
            Name = "Seven",
            LibraryRoot = profile.Paths.DefaultLibrary,
            Guest = Seven,
            InstallerIso = installer,
            Firmware = FirmwareKind.Uefi,
            WindowsEasyInstall = new WindowsInstallChoices { UserName = "Ann", Password = "first", ComputerName = "SEVEN", EditionIndex = 1, ProductKey = "AAAAA-AAAAA-AAAAA-AAAAA-AAAAA" },
        });
        var old = made with
        {
            Disks = [made.Disks[0] with { Bus = DiskBus.Auto }],
            Nics = [made.Nics[0] with { Model = null }],
            Media = [.. made.Media, new MediaConfig { Role = MediaRole.Drivers, File = installer }],
        };
        MachineStore.Save(old, Path.Combine(dir, MachineStore.FileName));
        // What a power on and a few minutes of Setup leave behind.
        File.WriteAllBytes(Path.Combine(dir, old.Disks[0].File), new byte[DiskState.UnusedBelowBytes + 4096]);
        File.WriteAllBytes(Path.Combine(dir, old.Firmware.VarsFile), new byte[512]);
        Assert.NotNull(InstallSignal.Prepare(old, dir));
        return (old, dir, installer);
    }

    [Fact]
    public void An_unfinished_install_starts_over_with_new_answers_and_what_it_wrote_is_erased()
    {
        using var profile = new TestProfile("start-over");
        var (old, dir, installer) = UnfinishedSeven(profile);
        Assert.Equal(InstallStage.Installing, InstallSignal.Read(old, dir).Stage);
        Assert.True(MachineFactory.CanRestartEasyInstall(old, dir));

        var again = MachineFactory.RestartEasyInstall(old, dir, new NewMachineRequest
        {
            Name = old.Name,
            LibraryRoot = profile.Paths.DefaultLibrary,
            Guest = Seven,
            InstallerIso = installer,
            Firmware = FirmwareKind.Bios,
            AdoptFirmware = true,
            WindowsEasyInstall = new WindowsInstallChoices { UserName = "Ann", Password = "second", ComputerName = "SEVEN", EditionIndex = 4, ProductKey = "BBBBB-BBBBB-BBBBB-BBBBB-BBBBB" },
        });

        // The abandoned attempt is gone: the disk is made again at the next power on, and the card is back at the start.
        Assert.False(File.Exists(Path.Combine(dir, old.Disks[0].File)));
        Assert.False(File.Exists(Path.Combine(dir, old.Firmware.VarsFile)));
        Assert.Equal(InstallStage.NotStarted, InstallSignal.Read(again, dir).Stage);
        // The new answers are the ones on the disc.
        var entered = WindowsAnswerFile.Read(AnswerFile(dir))!;
        Assert.Equal(("second", "BBBBB-BBBBB-BBBBB-BBBBB-BBBBB", 4), (entered.Password, entered.Key, entered.EditionIndex));
        Assert.Single(again.Media, x => x.Role == MediaRole.Unattended);
        // And the machine is now made of parts Windows 7's Setup can use, on the firmware it starts with.
        Assert.Equal(FirmwareKind.Bios, again.Firmware.Kind);
        Assert.Equal(DiskBus.Sata, again.Disks[0].Bus);
        Assert.Equal("e1000", again.Nics[0].Model);
        Assert.DoesNotContain(again.Media, x => x.Role == MediaRole.Drivers);
        Assert.Equal(again.Firmware.Kind, MachineStore.Load(Path.Combine(dir, MachineStore.FileName)).Firmware.Kind);
    }

    [Fact]
    public void A_finished_install_or_one_without_its_disc_cannot_be_started_over()
    {
        using var profile = new TestProfile("start-over-no");
        var (old, dir, installer) = UnfinishedSeven(profile);
        var request = new NewMachineRequest
        {
            Name = old.Name,
            LibraryRoot = profile.Paths.DefaultLibrary,
            Guest = Seven,
            InstallerIso = installer,
            WindowsEasyInstall = new WindowsInstallChoices { UserName = "Ann", ComputerName = "SEVEN" },
        };
        Assert.False(MachineFactory.CanRestartEasyInstall(old with { EasyInstall = null }, dir));
        Assert.False(MachineFactory.CanRestartEasyInstall(old with { IsTemplate = true }, dir));
        Assert.False(MachineFactory.CanRestartEasyInstall(old with { Media = [.. old.Media.Where(x => x.Role != MediaRole.Installer)] }, dir));

        // The guest said it finished: its disk now holds a system that is not Easy Install's to erase.
        File.AppendAllText(Path.Combine(dir, InstallSignal.FileName), InstallSignal.Marker + "\n");
        Assert.False(MachineFactory.CanRestartEasyInstall(old, dir));
        Assert.Throws<InvalidOperationException>(() => MachineFactory.RestartEasyInstall(old, dir, request));
        Assert.True(File.Exists(Path.Combine(dir, old.Disks[0].File)));
        Assert.Contains("AAAAA-AAAAA-AAAAA-AAAAA-AAAAA", AnswerFile(dir), StringComparison.Ordinal);
    }

    /// <summary>
    /// The person's path: the install card of a machine part way through its installation has "Change answers…"; the
    /// pages open already holding the name, say what will happen, and the last page starts the installation over.
    /// </summary>
    [Trait("Tier", "Smoke")]
    [Fact]
    public async Task The_install_card_changes_the_answers_and_starts_the_installation_over()
    {
        using var profile = new TestProfile("start-over-ui");
        var dir = Path.Combine(profile.Paths.DefaultLibrary, "Lab");
        Directory.CreateDirectory(dir);
        var iso = Path.Combine(profile.Root, "fedora.iso");
        IsoWriter.Write(iso, "Fedora-S-dvd-x86_64-41", new Dictionary<string, byte[]> { [".treeinfo"] = "[general]\n"u8.ToArray() }, keepLabelCase: true);
        var empty = new MachineConfig
        {
            Name = "Lab",
            Guest = new GuestConfig { Os = "linux" },
            Disks = [new DiskConfig { File = "disk0.qcow2", SizeGiB = 20 }],
            Media = [new MediaConfig { Role = MediaRole.Installer, File = iso, Connect = Connect.UntilInstalled }],
            MemoryMiB = 3072,
        };
        MachineStore.Save(empty, Path.Combine(dir, MachineStore.FileName));
        var installing = MachineFactory.AddEasyInstall(empty, dir, new NewMachineRequest
        {
            Name = empty.Name,
            LibraryRoot = profile.Paths.DefaultLibrary,
            Guest = new GuestConfig { Os = "linux", OsInfoId = "http://fedoraproject.org/fedora/41" },
            InstallerIso = iso,
            LinuxEasyInstall = new LinuxInstallChoices { UserName = "Ann", Password = "first", HostName = "lab" },
        });
        var disk = Path.Combine(dir, "disk0.qcow2");
        File.WriteAllBytes(disk, new byte[DiskState.UnusedBelowBytes + 4096]);
        Assert.NotNull(InstallSignal.Prepare(installing, dir));

        var seen = await Ui.Run(() =>
        {
            var shell = new ShellViewModel(profile.Paths, AppSettings.Load(profile.Paths)) { WatchUsb = false };
            var window = new MainWindow { DataContext = shell, Width = 1320, Height = 900 };
            Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            window.Show();
            _ = shell.StartAsync();
            Ui.PumpUntil(() => shell.Machines.Count == 1, "the library");
            Ui.Click(window, window.GetLogicalDescendants().OfType<ListBox>().First(l => l.Name == "Library").GetVisualDescendants().OfType<ListBoxItem>().First());
            Ui.PumpUntil(() => shell.Selected is { ShowChangeAnswers: true }, "the Change answers button");
            Ui.Pump(0.4);
            var page = window.GetVisualDescendants().OfType<MachineView>().Single();
            var button = page.GetLogicalDescendants().OfType<Button>().First(b => b.Name == "ChangeAnswers");
            var drawn = button.IsEffectivelyVisible && button.Bounds.Width > 0;
            // An install that began a moment ago is not yet offered "It has finished".
            var finishedOffered = page.GetLogicalDescendants().OfType<Button>().First(b => b.Name == "MarkInstalled").IsEffectivelyVisible;
            Ui.Capture(window, "s17", "change-answers-card-dark");
            Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            Ui.Pump(0.3);
            Ui.Capture(window, "s17", "change-answers-card-light");
            Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;

            Ui.Click(window, button);
            Ui.PumpUntil(() => shell.Wizard is { StartOver: true }, "the pages for this machine");
            var wizard = shell.Wizard!;
            Ui.PumpUntil(() => wizard.NextCommand.CanExecute(null), "the disc to be read");
            Ui.Pump(0.3);
            var view = window.GetVisualDescendants().OfType<NewMachineView>().Single();
            var title = view.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Name == "WizardTitle").Text;
            var note = view.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Name == "StartOverNote");
            var noteShown = note.IsEffectivelyVisible ? note.Text : null;
            // Opening the pages changes nothing: the disk Setup wrote is still there.
            var untouched = File.Exists(disk);
            Button Next() => view.GetLogicalDescendants().OfType<Button>().First(b => b.Name == "Next");
            Ui.Click(window, Next());
            Ui.PumpUntil(() => wizard.Step == 2, "the Easy Install page");
            Ui.Pump(0.3);
            var name = view.GetLogicalDescendants().OfType<TextBox>().First(t => t.Name == "UserName").Text;
            var password = view.GetLogicalDescendants().OfType<TextBox>().First(t => t.Name == "Password");
            password.Focus();
            window.KeyTextInput("Qontrol-2");
            Ui.PumpUntil(() => wizard.NextCommand.CanExecute(null), "a password to be typed");
            Ui.Capture(window, "s17", "change-answers-pages-dark");
            Ui.Click(window, Next());
            Ui.PumpUntil(() => wizard.Step == 5, "the summary");
            Ui.Pump(0.3);
            var nextText = Next().Content as string;
            var summary = view.GetLogicalDescendants().OfType<ItemsControl>().First(i => i.Name == "Summary").Items.OfType<DetailRow>().Select(r => r.Label).ToList();
            // A test never powers a machine on: untick it as a person would.
            var powerOn = view.GetLogicalDescendants().OfType<CheckBox>().First(c => c.Name == "PowerOnAfter");
            if (powerOn.IsChecked == true) Ui.Click(window, powerOn);
            Ui.PumpUntil(() => !wizard.PowerOnAfter, "power on unticked");
            Ui.Capture(window, "s17", "change-answers-summary-dark");
            Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            Ui.Pump(0.3);
            Ui.Capture(window, "s17", "change-answers-summary-light");
            Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            Ui.Click(window, Next());
            Ui.PumpUntil(() => shell.Wizard is null && shell.Selected is { Install.Stage: InstallStage.NotStarted }, "the installation to be back at its start");
            Ui.Pump(0.4);
            var after = window.GetVisualDescendants().OfType<MachineView>().Single().GetLogicalDescendants().OfType<TextBlock>().First(t => t.Name == "InstallTitle").Text;
            window.Close();
            return (drawn, title, noteShown, untouched, name, nextText, summary, after, finishedOffered);
        });

        Assert.True(seen.drawn);
        Assert.False(seen.finishedOffered);
        Assert.Equal("Change the answers for Lab", seen.title);
        Assert.Contains("erased", seen.noteShown, StringComparison.Ordinal);
        Assert.True(seen.untouched);
        Assert.Equal("Ann", seen.name);
        Assert.Equal("Start over with these answers", seen.nextText);
        Assert.Contains("Starting over", seen.summary);
        Assert.EndsWith("installs itself", seen.after, StringComparison.Ordinal);
        // What the abandoned attempt wrote is erased, and the machine is still the same machine.
        Assert.False(File.Exists(disk));
        var saved = MachineStore.Load(Path.Combine(dir, MachineStore.FileName));
        Assert.NotNull(saved.EasyInstall);
        Assert.Equal(3072, saved.MemoryMiB);
        Assert.Single(saved.Media, x => x.Role == MediaRole.Unattended);
    }

    [Fact]
    public void The_person_can_say_an_install_has_finished_when_the_guest_never_did()
    {
        using var profile = new TestProfile("mark-finished");
        var (old, dir, _) = UnfinishedSeven(profile);
        Assert.Equal(InstallStage.Installing, InstallSignal.Read(old, dir).Stage);
        var at = new DateTimeOffset(2026, 12, 21, 19, 0, 0, TimeSpan.Zero);
        InstallSignal.MarkFinished(dir, at);
        var progress = InstallSignal.Read(old, dir);
        Assert.Equal((InstallStage.Finished, at, false), (progress.Stage, progress.Finished, progress.Acknowledged));
        // Said twice, it is written once; and a finished install is no longer one to start over.
        InstallSignal.MarkFinished(dir, at.AddHours(1));
        Assert.Equal(at, InstallSignal.Read(old, dir).Finished);
        Assert.Single(File.ReadAllLines(Path.Combine(dir, InstallSignal.FileName)), l => l == InstallSignal.Marker);
        Assert.False(MachineFactory.CanRestartEasyInstall(old, dir));
    }

    /// <summary>
    /// An install that has run for a while with no word from the guest: the card offers "It has finished", and pressing
    /// it turns the card to "installed".
    /// </summary>
    [Trait("Tier", "Window")]
    [Fact]
    public async Task The_install_card_can_be_told_the_install_has_finished()
    {
        using var profile = new TestProfile("mark-finished-ui");
        var (old, dir, _) = UnfinishedSeven(profile);
        File.WriteAllText(Path.Combine(dir, InstallSignal.FileName), "started " + DateTimeOffset.Now.AddMinutes(-20).ToString("O", System.Globalization.CultureInfo.InvariantCulture) + "\n");
        var seen = await Ui.Run(() =>
        {
            var shell = new ShellViewModel(profile.Paths, AppSettings.Load(profile.Paths)) { WatchUsb = false };
            var window = new MainWindow { DataContext = shell, Width = 1320, Height = 900 };
            Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            window.Show();
            _ = shell.StartAsync();
            Ui.PumpUntil(() => shell.Machines.Count == 1, "the library");
            Ui.Click(window, window.GetLogicalDescendants().OfType<ListBox>().First(l => l.Name == "Library").GetVisualDescendants().OfType<ListBoxItem>().First());
            Ui.PumpUntil(() => shell.Selected is { ShowMarkInstalled: true }, "the It has finished button");
            Ui.Pump(0.4);
            var page = window.GetVisualDescendants().OfType<MachineView>().Single();
            string? Title() => page.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Name == "InstallTitle").Text;
            var before = Title();
            Ui.Capture(window, "s17", "install-card-it-has-finished-dark");
            Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            Ui.Pump(0.3);
            Ui.Capture(window, "s17", "install-card-it-has-finished-light");
            Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            Ui.Click(window, page.GetLogicalDescendants().OfType<Button>().First(b => b.Name == "MarkInstalled"));
            Ui.PumpUntil(() => shell.Selected is { Install.Stage: InstallStage.Finished }, "the card to say installed");
            Ui.Pump(0.3);
            var after = Title();
            var stillOffered = page.GetLogicalDescendants().OfType<Button>().First(b => b.Name == "MarkInstalled").IsEffectivelyVisible
                               || page.GetLogicalDescendants().OfType<Button>().First(b => b.Name == "ChangeAnswers").IsEffectivelyVisible;
            window.Close();
            return (before, after, stillOffered);
        });

        Assert.StartsWith("Installing Windows 7", seen.before, StringComparison.Ordinal);
        Assert.EndsWith("is installed", seen.after, StringComparison.Ordinal);
        Assert.False(seen.stillOffered);
    }

    /// <summary>
    /// The hardware page for a system chosen by hand: Windows 7 starts on BIOS, labeled as the recommendation with the
    /// reason, and choosing UEFI anyway says what goes wrong. The control: Windows 10 starts on UEFI and BIOS carries no warning.
    /// </summary>
    [Trait("Tier", "Window")]
    [Fact]
    public async Task The_hardware_page_recommends_the_firmware_the_system_installs_on_and_warns_against_the_other()
    {
        using var profile = new TestProfile("firmware-advice");
        Directory.CreateDirectory(profile.Paths.DefaultLibrary);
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
            Ui.Click(window, Named<RadioButton>("SourceLater"));
            Ui.PumpUntil(() => wizard.Source == SourceKind.Later, "install later");
            Ui.Click(window, Named<Button>("Next"));
            Ui.PumpUntil(() => wizard.Step == 1, "the system page");

            (string? Uefi, string? Bios, bool BiosChecked, string? Reason, string? Warning) Hardware(string system, string shot)
            {
                wizard.GuestOverride = wizard.GuestChoices.First(c => c.Label == system);
                Ui.PumpUntil(() => wizard.MemoryReason.Length > 0, "the recommendations", 20);
                for (var guard = 0; wizard.Step < 4 && guard < 6; guard++)
                {
                    Ui.Click(window, Named<Button>("Next"));
                    Ui.Pump(0.2);
                }

                var before = (Named<RadioButton>("FirmwareUefi").Content as string, Named<RadioButton>("FirmwareBios").Content as string,
                    Named<RadioButton>("FirmwareBios").IsChecked == true, Named<TextBlock>("FirmwareReason").Text);
                // Choose the other one, as a person who knows better would.
                Ui.Click(window, Named<RadioButton>(before.Item3 ? "FirmwareUefi" : "FirmwareBios"));
                Ui.Pump(0.3);
                var warning = Named<TextBlock>("FirmwareWarning");
                var shown = warning.IsEffectivelyVisible ? warning.Text : null;
                Ui.Capture(window, "s17", shot + "-dark");
                Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
                Ui.Pump(0.3);
                Ui.Capture(window, "s17", shot + "-light");
                Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
                // Back to the system page for the next system.
                for (var guard = 0; wizard.Step > 1 && guard < 6; guard++)
                {
                    Ui.Click(window, Named<Button>("Back"));
                    Ui.Pump(0.2);
                }

                return (before.Item1, before.Item2, before.Item3, before.Item4, shown);
            }

            var seven = Hardware("Windows 7", "firmware-windows-7-uefi-chosen");
            var ten = Hardware("Windows 10", "firmware-windows-10-bios-chosen");
            // Windows 10's recommendation depends on this computer having UEFI firmware for machines installed.
            var hasUefi = VmQontrol.Core.Hosts.FirmwareLocator.Find(shell.HostAsync().GetAwaiter().GetResult().FirmwareFiles, false) is not null;
            window.Close();
            return (seven, ten, hasUefi);
        });

        Assert.Equal(("UEFI", "BIOS (recommended)", true), (seen.seven.Uefi, seen.seven.Bios, seen.seven.BiosChecked));
        Assert.Contains("Windows 7 was made for BIOS computers", seen.seven.Reason, StringComparison.Ordinal);
        Assert.Contains("can stop while starting", seen.seven.Warning, StringComparison.Ordinal);
        if (seen.hasUefi)
        {
            Assert.Equal(("UEFI (recommended)", "BIOS", false), (seen.ten.Uefi, seen.ten.Bios, seen.ten.BiosChecked));
            Assert.Null(seen.ten.Warning);
        }
        else
        {
            Assert.Equal(("UEFI", "BIOS (recommended)", true), (seen.ten.Uefi, seen.ten.Bios, seen.ten.BiosChecked));
            Assert.Contains("no UEFI firmware", seen.ten.Warning, StringComparison.Ordinal);
        }
    }
}
