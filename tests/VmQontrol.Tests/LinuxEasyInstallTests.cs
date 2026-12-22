using VmQontrol.Core.Install;
using VmQontrol.Core.Machines;
using VmQontrol.Core.Media;
using VmQontrol.Core.Qemu;

namespace VmQontrol.Tests;

public sealed class LinuxEasyInstallTests
{
    private static readonly LinuxInstallChoices Choices = new() { UserName = "Ann", Password = "s3cret", HostName = "lab-box", TimeZone = "America/Phoenix" };

    [Fact]
    public void Ubuntu_autoinstall_carries_the_account_hashed_and_the_agents()
    {
        var yaml = LinuxEasyInstall.UbuntuAutoinstall(Choices, Sha512Crypt.Hash("s3cret", "salt"));
        Assert.StartsWith("#cloud-config\nautoinstall:", yaml, StringComparison.Ordinal);
        Assert.Contains("username: ann", yaml, StringComparison.Ordinal);
        Assert.Contains("password: \"$6$salt$", yaml, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret", yaml, StringComparison.Ordinal);
        Assert.Contains("- qemu-guest-agent", yaml, StringComparison.Ordinal);
        Assert.Contains("timezone: America/Phoenix", yaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Kickstart_and_preseed_never_carry_the_password_in_clear()
    {
        var hash = Sha512Crypt.Hash("s3cret", "salt");
        var ks = LinuxEasyInstall.Kickstart(Choices, hash);
        var preseed = LinuxEasyInstall.Preseed(Choices, hash);
        Assert.Contains("user --name=ann", ks, StringComparison.Ordinal);
        Assert.Contains("--iscrypted --password=$6$salt$", ks, StringComparison.Ordinal);
        Assert.Contains("d-i passwd/user-password-crypted password $6$salt$", preseed, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret", ks + preseed, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("My Lab Box!", "my-lab-box")]
    [InlineData("Ubuntu 24.04", "ubuntu-24-04")]
    [InlineData("!!!", "vm")]
    public void Host_names_follow_the_rules(string machine, string host) => Assert.Equal(host, LinuxEasyInstall.HostName(machine));

    [Fact]
    public void A_Fedora_family_disc_gets_a_kickstart_volume_labeled_OEMDRV_and_no_kernel_boot()
    {
        using var profile = new TestProfile("ks");
        var iso = Path.Combine(profile.Root, "fedora.iso");
        IsoWriter.Write(iso, "Fedora-S-dvd-x86_64-41", new Dictionary<string, byte[]> { [".treeinfo"] = "[general]\n"u8.ToArray() }, keepLabelCase: true);
        Assert.Equal(LinuxInstaller.Anaconda, LinuxEasyInstall.Detect(iso));
        var (media, boot) = LinuxEasyInstall.Prepare(LinuxInstaller.Anaconda, iso, profile.Root, Choices);
        Assert.Null(boot);
        Assert.Equal("OEMDRV", IsoVolume.Read(Path.Combine(profile.Root, media.Single().File))!.VolumeId);
        using var ks = IsoFiles.Open(Path.Combine(profile.Root, "kickstart.iso"))!;
        Assert.Contains("autopart", System.Text.Encoding.UTF8.GetString(ks.Read("ks.cfg")!), StringComparison.Ordinal);
    }

    [Fact]
    public void A_direct_kernel_boot_is_used_only_until_the_system_is_installed()
    {
        var m = new MachineConfig
        {
            Name = "u",
            Disks = [new DiskConfig { File = "disk0.qcow2" }],
            KernelBoot = new KernelBootConfig { Kernel = "installer-vmlinuz", Initrd = "installer-initrd", Append = "autoinstall ds=nocloud quiet ---" },
        };
        LaunchContext Ctx(bool used) => new() { Host = RecordedHost.Load(), MachineDirectory = "/vms/u", Runtime = new RuntimePaths("/run/u"), SystemDiskUsed = used, FileExists = _ => false, FirmwareFormat = _ => "raw" };
        var installing = QemuCommandBuilder.Build(m, Ctx(false)).Args.ToList();
        Assert.Equal("/vms/u/installer-vmlinuz", installing[installing.IndexOf("-kernel") + 1]);
        Assert.Equal("autoinstall ds=nocloud quiet ---", installing[installing.IndexOf("-append") + 1]);
        Assert.DoesNotContain("-kernel", QemuCommandBuilder.Build(m, Ctx(true)).Args);
    }

    [Fact]
    public void A_Linux_answer_disc_is_attached_while_installing_and_not_after()
    {
        var m = new MachineConfig
        {
            Name = "u",
            Disks = [new DiskConfig { File = "disk0.qcow2" }],
            Media = [new MediaConfig { Role = MediaRole.Installer, File = "ubuntu.iso", Connect = Connect.UntilInstalled },
                     new MediaConfig { Role = MediaRole.Unattended, File = "autoinstall.iso", Connect = Connect.UntilInstalled }],
        };
        LaunchContext Ctx(bool used) => new() { Host = RecordedHost.Load(), MachineDirectory = "/vms/u", Runtime = new RuntimePaths("/run/u"), SystemDiskUsed = used, FileExists = _ => false, FirmwareFormat = _ => "raw" };
        Assert.Contains("media=cdrom,index=2,file=/vms/u/autoinstall.iso", QemuCommandBuilder.Build(m, Ctx(false)).Args);
        Assert.DoesNotContain(QemuCommandBuilder.Build(m, Ctx(true)).Args, a => a.Contains("autoinstall.iso", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Eldritich", "eldritich")]
    [InlineData("Jane Doe", "janedoe")]
    [InlineData("2fast", "u2fast")]
    [InlineData("  ", "user")]
    public void Account_names_are_ones_every_installer_accepts(string person, string account) => Assert.Equal(account, LinuxEasyInstall.AccountName(person));

    [Fact]
    public void The_SSH_hint_names_the_account_Easy_Install_made()
    {
        Assert.Equal("ssh -p 22220 jane@localhost", new GuestConfig { Account = "jane" }.SshCommand(22220));
        Assert.Equal("ssh -p 22220 user@localhost", new GuestConfig().SshCommand(22220));
        var hash = Sha512Crypt.Hash("x");
        var choices = new LinuxInstallChoices { UserName = "Jane Doe", Password = "x", HostName = "h" };
        Assert.Contains("--name=janedoe ", LinuxEasyInstall.Kickstart(choices, hash), StringComparison.Ordinal);
        Assert.Contains("passwd/username string janedoe", LinuxEasyInstall.Preseed(choices, hash), StringComparison.Ordinal);
        Assert.Contains("username: janedoe", LinuxEasyInstall.UbuntuAutoinstall(choices, hash), StringComparison.Ordinal);
    }

    /// <summary>
    /// A Fedora-family live disc has the installer discs' boot kernel but starts a desktop, where nothing reads a
    /// kickstart: Easy Install is not offered for it. The installer discs are answered as before.
    /// </summary>
    [Fact]
    public void A_live_disc_is_not_offered_Easy_Install_and_an_installer_disc_is()
    {
        static LinuxInstaller On(params string[] files) => LinuxEasyInstall.Detect(files.Contains);
        Assert.Equal(LinuxInstaller.None, On("images/pxeboot/vmlinuz", "images/pxeboot/initrd.img", "LiveOS/squashfs.img"));
        Assert.Equal(LinuxInstaller.Anaconda, On("images/pxeboot/vmlinuz", "images/install.img", ".treeinfo"));
        Assert.Equal(LinuxInstaller.Anaconda, On("images/pxeboot/vmlinuz", "images/install.img"));
        Assert.Equal(LinuxInstaller.Anaconda, On(".treeinfo", "LiveOS/squashfs.img"));
        Assert.Equal(LinuxInstaller.Ubuntu, On("casper/vmlinuz", "casper/initrd"));
        Assert.Equal(LinuxInstaller.Debian, On("install.amd/vmlinuz", "install.amd/initrd.gz"));
        Assert.Equal(LinuxInstaller.None, On("README"));
    }
}
