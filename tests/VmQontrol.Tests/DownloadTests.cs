using VmQontrol.Core.Downloads;
using VmQontrol.Core.Import;
using VmQontrol.Core.Machines;
using VmQontrol.Core.Media;

namespace VmQontrol.Tests;

public sealed class DownloadTests
{
    [Fact]
    public void The_catalog_groups_systems_and_orders_releases_newest_first()
    {
        var systems = Catalog.Parse("""
            [{"Display Name":"Ubuntu","OS":"ubuntu","Release":"9.10","Option":"","PNG":"u.png"},
             {"Display Name":"Ubuntu","OS":"ubuntu","Release":"24.04","Option":"","PNG":"u.png"},
             {"Display Name":"Ubuntu","OS":"ubuntu","Release":"daily-live","Option":"","PNG":"u.png"},
             {"Display Name":"Alpine Linux","OS":"alpine","Release":"v3.22","Option":"","PNG":"a.png"}]
            """);
        Assert.Equal(["Alpine Linux", "Ubuntu"], systems.Select(s => s.DisplayName));
        Assert.Equal(["24.04", "9.10", "daily-live"], systems[1].Entries.Select(e => e.Release));
    }

    [Fact]
    public void A_downloaded_quickemu_machine_is_adopted_with_paths_inside_its_own_folder()
    {
        using var profile = new TestProfile("adopt");
        var staging = Path.Combine(profile.Root, "staging");
        Directory.CreateDirectory(Path.Combine(staging, "ubuntu-24.04"));
        File.WriteAllText(Path.Combine(staging, "ubuntu-24.04", "ubuntu-24.04.iso"), "x");
        File.WriteAllText(Path.Combine(staging, "ubuntu-24.04.conf"), "guest_os=\"linux\"\ndisk_img=\"ubuntu-24.04/disk.qcow2\"\niso=\"ubuntu-24.04/ubuntu-24.04.iso\"\n");
        var import = QuickemuImporter.Import(Path.Combine(staging, "ubuntu-24.04.conf"));
        var (m, dir) = DownloadJob.Adopt(import, profile.Paths.DefaultLibrary, "Ubuntu 24.04");
        Assert.Equal(Path.Combine(profile.Paths.DefaultLibrary, "Ubuntu 24.04"), dir);
        Assert.Equal("ubuntu-24.04.iso", m.Media.Single(x => x.Role == MediaRole.Installer).File);
        Assert.Equal("disk.qcow2", m.Disks[0].File);
        Assert.Null(m.ImportedFrom);
        Assert.True(File.Exists(Path.Combine(dir, "vm.json")));
        Assert.False(Directory.Exists(Path.Combine(staging, "ubuntu-24.04")));
    }

    /// <summary>
    /// A Windows Server download whose helper driver disc arrived as an error page is still a machine: the bad file is
    /// left out and deleted, and the system's own disc stays. The control: a real disc in that place is kept.
    /// </summary>
    [Fact]
    public void A_download_whose_driver_disc_is_an_error_page_is_kept_without_it()
    {
        using var profile = new TestProfile("bad-drivers");
        var staging = Path.Combine(profile.Root, "staging");
        var folder = Path.Combine(staging, "windows-server-2022");
        Directory.CreateDirectory(folder);
        IsoWriter.Write(Path.Combine(folder, "server.iso"), "SERVER_EVAL", new Dictionary<string, byte[]> { ["README"] = "x"u8.ToArray() });
        File.WriteAllText(Path.Combine(folder, "virtio-win.iso"), "<html><body>Checking your browser…</body></html>");
        var conf = Path.Combine(staging, "windows-server-2022.conf");
        File.WriteAllText(conf, "guest_os=\"windows-server\"\ndisk_img=\"windows-server-2022/disk.qcow2\"\niso=\"windows-server-2022/server.iso\"\nfixed_iso=\"windows-server-2022/virtio-win.iso\"\n");
        var raw = QuickemuImporter.Import(conf);
        // As it arrives, the machine is refused over the helper disc.
        Assert.Contains(MachineChecks.Problems(raw.Machine, raw.MachineDirectory), p => p.Contains("driver disc", StringComparison.Ordinal));

        var import = DownloadJob.WithoutUnusableDriverDisc(raw);
        Assert.Empty(MachineChecks.Problems(import.Machine, import.MachineDirectory));
        Assert.DoesNotContain(import.Machine.Media, x => x.Role == MediaRole.Drivers);
        Assert.Single(import.Machine.Media, x => x.Role == MediaRole.Installer);
        Assert.False(File.Exists(Path.Combine(folder, "virtio-win.iso")));
        Assert.Contains(import.Notes, n => n.Contains("Guest tools card", StringComparison.Ordinal));

        // The control: the real driver disc (its label and its installer on it) stays in.
        IsoWriter.Write(Path.Combine(folder, "virtio-win.iso"), "virtio-win-0.1.285", new Dictionary<string, byte[]> { ["virtio-win-guest-tools.exe"] = "MZ"u8.ToArray() }, keepLabelCase: true);
        var kept = DownloadJob.WithoutUnusableDriverDisc(QuickemuImporter.Import(conf));
        Assert.Single(kept.Machine.Media, x => x.Role == MediaRole.Drivers);
    }

    [Fact]
    public void A_download_quickget_could_not_find_says_whose_fault_it_is_and_the_way_around()
    {
        var entry = new CatalogEntry("Example Linux", "example", "1.0", "desktop", "");
        var broken = DownloadJob.NoMachineMessage(entry, "curl: option : blank argument where content is expected\ncurl: try 'curl --help' for more information\n");
        Assert.Contains("could not find Example Linux's download", broken[0], StringComparison.Ordinal);
        Assert.Contains("installer disc image", broken[1], StringComparison.Ordinal);
        Assert.Contains("blank argument", broken[^1], StringComparison.Ordinal);
        // A release the catalog no longer has is named as that, not as a fault.
        var gone = DownloadJob.NoMachineMessage(entry, "ERROR! Example Linux 1.0 is not a supported release.\n - Supported releases: 1.1\n");
        Assert.Contains("no longer offered", gone[0], StringComparison.Ordinal);
        Assert.Contains("Supported releases: 1.1", gone[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void A_plain_Windows_download_without_its_driver_disc_gets_parts_Setup_has_drivers_for()
    {
        using var profile = new TestProfile("bad-drivers-windows");
        var staging = Path.Combine(profile.Root, "staging");
        Directory.CreateDirectory(Path.Combine(staging, "windows-10"));
        IsoWriter.Write(Path.Combine(staging, "windows-10", "windows.iso"), "WINDOWS", new Dictionary<string, byte[]> { ["README"] = "x"u8.ToArray() });
        var conf = Path.Combine(staging, "windows-10.conf");
        File.WriteAllText(conf, "guest_os=\"windows\"\ndisk_img=\"windows-10/disk.qcow2\"\niso=\"windows-10/windows.iso\"\nfixed_iso=\"windows-10/virtio-win.iso\"\n");
        var import = DownloadJob.WithoutUnusableDriverDisc(QuickemuImporter.Import(conf));
        Assert.Equal(DiskBus.Sata, import.Machine.Disks[0].Bus);
        Assert.Equal("e1000", import.Machine.Nics[0].Model);
        Assert.DoesNotContain(import.Machine.Media, x => x.Role == MediaRole.Drivers);
    }

    /// <summary>A real download through quickget (TinyCore, about 17 MB): verified, adopted, and its staging folder gone.</summary>
    [Trait("Tier", "Guest")]
    [Fact]
    public async Task A_real_download_becomes_a_ready_machine()
    {
        Assert.SkipWhen(!File.Exists("/usr/bin/quickget"), "quickget is not installed");
        using var profile = new TestProfile("download");
        Directory.CreateDirectory(profile.Paths.DefaultLibrary);
        var reports = new List<DownloadProgress>();
        var job = new DownloadJob(new CatalogEntry("Tiny Core Linux", "tinycore", "15", "Core", ""), profile.Paths.DefaultLibrary, "Tiny Core");
        var (m, dir) = await job.RunAsync(new Progress<DownloadProgress>(reports.Add), TestContext.Current.CancellationToken);
        Assert.Empty(MachineChecks.Problems(m, dir));
        Assert.NotNull(VmQontrol.Core.Media.IsoVolume.Read(Path.Combine(dir, m.Media.Single(x => x.Role == MediaRole.Installer).File)));
        Assert.False(Directory.Exists(Path.Combine(profile.Paths.DefaultLibrary, ".downloads")));
        Assert.Contains(reports, r => r.ExpectedBytes is > 10_000_000);
    }

    [Fact]
    public void A_short_catalog_entry_gets_a_staging_folder_too()
    {
        // macOS, Alpine and every entry without an edition made a name under 48 characters, and cutting it threw.
        var shortName = DownloadJob.StagingName(new CatalogEntry("macOS", "macos", "sonoma", "", ""));
        Assert.StartsWith("macos-sonoma-", shortName, StringComparison.Ordinal);
        Assert.NotEqual(shortName, DownloadJob.StagingName(new CatalogEntry("macOS", "macos", "sonoma", "", "")));
        var longName = DownloadJob.StagingName(new CatalogEntry("Windows", "windows", "11", "English International", ""));
        Assert.True(longName.Length <= 48, longName);
        Assert.False(longName.EndsWith('-'));
    }
}
