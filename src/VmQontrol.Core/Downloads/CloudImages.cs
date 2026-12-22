using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using VmQontrol.Core.Install;
using VmQontrol.Core.Machines;
using VmQontrol.Core.Media;
using VmQontrol.Core.Runtime;

namespace VmQontrol.Core.Downloads;

/// <summary>An official cloud image VM Qontrol can make a ready machine from (D39).</summary>
public sealed record CloudImage(string Id, string DisplayName, string OsInfoId, string Summary);

/// <summary>
/// The image file chosen for a <see cref="CloudImage"/> today, the checksum its publisher lists for it, and how that was
/// vouched for: <see cref="Signed"/> when the checksum list's own signature was checked, <see cref="ImageSignature"/> when
/// the publisher signs the image itself (Alpine), checked once it has arrived.
/// </summary>
public sealed record ResolvedCloudImage(CloudImage Image, Uri File, string FileName, HashAlgorithmName Algorithm, string Checksum, bool Signed = false, byte[]? ImageSignature = null);

/// <summary>What the person chose for the new machine; <see cref="Password"/> may be empty when an SSH key is given.</summary>
public sealed record CloudChoices
{
    public required string Name { get; init; }
    public required string UserName { get; init; }
    public string Password { get; init; } = "";
    public IReadOnlyList<string> SshKeys { get; init; } = [];
    public long DiskGiB { get; init; } = 20;
    public long MemoryMiB { get; init; } = 2048;
    public int Cores { get; init; } = 2;
}

/// <summary>
/// Ready-made Linux machines in seconds, as multipass, Proxmox, Hyper-V Quick Create and UTM's gallery make them (D39):
/// the distribution's own cloud image, checked against the checksum it publishes, copied and grown to the chosen size,
/// with a cloud-init disc that makes the account (password and/or SSH key), names the machine, and installs the QEMU
/// guest agent, so its address, clean shutdown and SSH command work from the first boot. No installer runs.
/// Downloaded images are kept, so the next machine from the same image takes seconds.
/// </summary>
public static partial class CloudImages
{
    public static readonly IReadOnlyList<CloudImage> All =
    [
        new("ubuntu-26.04", "Ubuntu 26.04 LTS", "http://ubuntu.com/ubuntu/26.04", "Ubuntu Server, the newest long-term release"),
        new("ubuntu-24.04", "Ubuntu 24.04 LTS", "http://ubuntu.com/ubuntu/24.04", "Ubuntu Server, the previous long-term release"),
        new("debian-13", "Debian 13", "http://debian.org/debian/13", "Debian's generic cloud image"),
        new("debian-12", "Debian 12", "http://debian.org/debian/12", "Debian's generic cloud image, the previous release"),
        new("fedora", "Fedora Cloud", "http://fedoraproject.org/fedora/unknown", "Fedora's newest Cloud Base image"),
        new("alpine", "Alpine Linux", "http://alpinelinux.org/alpinelinux/unknown", "Alpine's newest cloud image, tiny and quick"),
        new("arch", "Arch Linux", "http://archlinux.org/archlinux/rolling", "Arch's official cloud image, a rolling release"),
    ];

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(2) };

    public static string CacheFolder(QontrolPaths paths) => CacheOverride ?? Path.Combine(paths.Data, "cloud-images");

    /// <summary>Tests: one kept copy of each image across test profiles (scratch/images/cloud), not a download per run.</summary>
    internal static string? CacheOverride { get; set; }

    /// <summary>Finds today's file and its published checksum (the distributions' own servers, over HTTPS).</summary>
    public static async Task<ResolvedCloudImage> ResolveAsync(CloudImage image, CancellationToken ct = default)
    {
        try
        {
            switch (image.Id)
            {
                case "ubuntu-26.04" or "ubuntu-24.04":
                {
                    var v = image.Id[7..];
                    var dir = $"https://cloud-images.ubuntu.com/releases/{v}/release/";
                    var name = $"ubuntu-{v}-server-cloudimg-amd64.img";
                    var sums = await GetBytesAsync(dir + "SHA256SUMS", ct).ConfigureAwait(false);
                    var signature = await GetBytesAsync(dir + "SHA256SUMS.gpg", ct).ConfigureAwait(false);
                    var check = await CheckedSumsAsync(Signatures.UbuntuCloud, sums, signature, $"{image.DisplayName}'s checksum list", ct).ConfigureAwait(false);
                    return new(image, new Uri(dir + name), name, HashAlgorithmName.SHA256, SumsLine(Encoding.UTF8.GetString(sums), name), check.Checked);
                }

                case "debian-13" or "debian-12":
                {
                    var (code, n) = image.Id == "debian-13" ? ("trixie", "13") : ("bookworm", "12");
                    var dir = $"https://cloud.debian.org/images/cloud/{code}/latest/";
                    // Debian signs its installer discs' checksums, but not the cloud images' (no SHA512SUMS.sign exists):
                    // the checksum list over HTTPS from cloud.debian.org decides.
                    // "generic", not "genericcloud": the cloud kernel has no graphics driver at all (no DRM), so the
                    // machine's screen stayed black for good; generic is the same cloud-init image with the full kernel.
                    var name = $"debian-{n}-generic-amd64.qcow2";
                    return new(image, new Uri(dir + name), name, HashAlgorithmName.SHA512, SumsLine(await GetTextAsync(dir + "SHA512SUMS", ct).ConfigureAwait(false), name));
                }

                case "fedora":
                {
                    // Fedora's own list of every release image with its checksum (what Fedora Media Writer reads); the
                    // mirrors' directory listings differ in format and freshness, so they are not read.
                    var json = System.Text.Json.Nodes.JsonNode.Parse(await GetTextAsync("https://fedoraproject.org/releases.json", ct).ConfigureAwait(false)) as System.Text.Json.Nodes.JsonArray;
                    var newest = (json ?? []).OfType<System.Text.Json.Nodes.JsonObject>()
                        .Select(o => (Version: (string?)o["version"], Variant: (string?)o["variant"], Arch: (string?)o["arch"], Link: (string?)o["link"], Sha: (string?)o["sha256"]))
                        .Where(x => x is { Variant: "Cloud", Arch: "x86_64", Link: { } l, Sha.Length: 64 } && int.TryParse(x.Version, out _) && FedoraImage().IsMatch(Path.GetFileName(l)))
                        .OrderByDescending(x => int.Parse(x.Version!, System.Globalization.CultureInfo.InvariantCulture)).FirstOrDefault();
                    if (newest.Link is not { } link) throw new DownloadFailedException(["Fedora's release list names no Cloud Base image right now. Try again later."]);
                    // The list is not signed, but the CHECKSUM file beside the image is (clear-signed by that release's
                    // key): both must name the same checksum. It comes through Fedora's mirrors, so a few tries.
                    var file = Path.GetFileName(link);
                    var signed = await FedoraSignedHashAsync(link, file, ct).ConfigureAwait(false);
                    if (signed.Hash is { } h && !string.Equals(h, newest.Sha, StringComparison.OrdinalIgnoreCase))
                        throw new DownloadFailedException([$"Fedora's signed checksum for {file} differs from the one its release list names, so nothing was downloaded."]);
                    return new(image, new Uri(link), file, HashAlgorithmName.SHA256, newest.Sha!, signed.Checked);
                }

                case "alpine":
                {
                    const string dir = "https://dl-cdn.alpinelinux.org/alpine/latest-stable/releases/cloud/";
                    var name = Links(await GetTextAsync(dir, ct).ConfigureAwait(false)).Select(l => AlpineImage().Match(l)).Where(m => m.Success)
                        .OrderByDescending(m => Version.Parse(m.Groups[1].Value)).ThenByDescending(m => int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture))
                        .Select(m => m.Value).FirstOrDefault() ?? throw new DownloadFailedException(["Alpine's server lists no cloud image right now. Try again later."]);
                    // Alpine signs each image itself (its .asc), checked once the image has arrived.
                    var signature = await GetBytesAsync(dir + name + ".asc", ct).ConfigureAwait(false);
                    return new(image, new Uri(dir + name), name, HashAlgorithmName.SHA512, SumsLine(await GetTextAsync(dir + name + ".sha512", ct).ConfigureAwait(false), name, alone: true), ImageSignature: signature);
                }

                case "arch":
                {
                    // Arch's own image builds (the arch-boxes project). The newest dated file is taken by name, so a new
                    // build replaces the kept one; its checksum file is signed with the project's key.
                    const string dir = "https://geo.mirror.pkgbuild.com/images/latest/";
                    var name = Links(await GetTextAsync(dir, ct).ConfigureAwait(false)).Select(l => ArchImage().Match(l)).Where(m => m.Success)
                        .OrderByDescending(m => m.Groups[1].Value, StringComparer.Ordinal).ThenByDescending(m => long.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture))
                        .Select(m => m.Value).FirstOrDefault() ?? throw new DownloadFailedException(["Arch's server lists no cloud image right now. Try again later."]);
                    var sums = await GetBytesAsync(dir + name + ".SHA256", ct).ConfigureAwait(false);
                    var signature = await GetBytesAsync(dir + name + ".SHA256.sig", ct).ConfigureAwait(false);
                    var check = await CheckedSumsAsync(Signatures.ArchBoxes, sums, signature, $"{image.DisplayName}'s checksum", ct).ConfigureAwait(false);
                    return new(image, new Uri(dir + name), name, HashAlgorithmName.SHA256, SumsLine(Encoding.UTF8.GetString(sums), name), check.Checked);
                }

                default:
                    throw new DownloadFailedException([$"No cloud image is known as {image.Id}."]);
            }
        }
        catch (HttpRequestException ex)
        {
            throw new DownloadFailedException([$"{image.DisplayName}'s download server could not be reached ({ex.Message}). Check the connection and try again."]);
        }
    }

    /// <summary>The image on this computer, downloaded and checked once; a kept copy is checked again before use.</summary>
    public static async Task<string> GetAsync(QontrolPaths paths, ResolvedCloudImage r, IProgress<DownloadProgress> progress, CancellationToken ct = default)
    {
        var folder = KeptFolder(paths, r.Image);
        var target = Path.Combine(folder, r.FileName);
        if (File.Exists(target))
        {
            progress.Report(new DownloadProgress(0, null, "Checking the kept image…"));
            if (await MatchesAsync(target, r, ct).ConfigureAwait(false))
            {
                DropOlder(folder, r.FileName);
                return target;
            }

            File.Delete(target); // the publisher has a newer build under the same name
        }

        var partial = target + ".part";
        progress.Report(new DownloadProgress(0, null, $"Downloading {r.Image.DisplayName}…"));
        var size = await ResumableDownload.ToPartialAsync(Http, r.File, partial, progress, $"Downloading {r.Image.DisplayName}…", r.Image.DisplayName, ct).ConfigureAwait(false);
        progress.Report(new DownloadProgress(size ?? 0, size, "Checking the download against its published checksum…"));
        if (!await MatchesAsync(partial, r, ct).ConfigureAwait(false))
        {
            File.Delete(partial);
            throw new DownloadFailedException([$"The download does not match the checksum {r.Image.DisplayName} publishes, so it was deleted. Try again; if it happens again, the server or the connection is damaging it."]);
        }

        if (r.ImageSignature is { } signature)
        {
            progress.Report(new DownloadProgress(size ?? 0, size, $"Checking {r.Image.DisplayName}'s signature…"));
            try
            {
                await Signatures.VerifyDetachedAsync(Signatures.AlpineCloud, signature, partial, $"{r.Image.DisplayName}'s image", ct).ConfigureAwait(false);
            }
            catch
            {
                File.Delete(partial);
                throw;
            }
        }

        File.Move(partial, target, overwrite: true);
        Log.Info($"Cloud image downloaded and checked: {r.File} → {target}");
        DropOlder(folder, r.FileName);
        return target;
    }

    /// <summary>
    /// Each image keeps its own folder, holding only its newest file: a point release or respin (Alpine 3.24.3 → 3.24.4,
    /// a new Fedora build) replaces the old file instead of piling up beside it. Files kept loose by 0.0.5's builds are
    /// moved into their image's folder.
    /// </summary>
    internal static string KeptFolder(QontrolPaths paths, CloudImage image)
    {
        var root = CacheFolder(paths);
        var folder = Path.Combine(root, image.Id);
        Directory.CreateDirectory(folder);
        foreach (var loose in Directory.EnumerateFiles(root))
        {
            var name = Path.GetFileName(loose);
            if (!name.StartsWith(FilePrefix(image), StringComparison.Ordinal)) continue;
            try { File.Move(loose, Path.Combine(folder, name), overwrite: true); }
            catch (IOException) { }
        }

        return folder;
    }

    private static string FilePrefix(CloudImage image) => image.Id switch
    {
        "fedora" => "Fedora-Cloud-",
        "alpine" => "alpine-",
        "arch" => "Arch-Linux-",
        var id => id + "-", // ubuntu-26.04-…, debian-13-…
    };

    internal static void DropOlder(string folder, string keep)
    {
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var name = Path.GetFileName(file);
            if (name == keep || name == keep + ".part") continue;
            try { File.Delete(file); Log.Info($"Older cloud image removed: {name}"); }
            catch (IOException) { }
        }
    }

    /// <summary>Makes the machine: the image copied as its own disk and grown, the cloud-init disc, and its settings.</summary>
    public static async Task<(MachineConfig Machine, string Directory)> CreateAsync(string libraryRoot, CloudImage image, string imageFile, CloudChoices c, CancellationToken ct = default)
    {
        var dir = MachineFactory.FolderFor(libraryRoot, c.Name);
        Directory.CreateDirectory(dir);
        try
        {
            var disk = Path.Combine(dir, "disk0.qcow2");
            // A disk of its own (not linked to the kept image), so the image can be deleted or replaced at any time.
            await QemuImg.RunAsync(ct, "convert", "-q", "-O", "qcow2", imageFile, disk).ConfigureAwait(false);
            await QemuImg.RunAsync(ct, "resize", "-q", disk, $"{c.DiskGiB}G").ConfigureAwait(false);
            var account = LinuxEasyInstall.AccountName(c.UserName);
            IsoWriter.Write(Path.Combine(dir, SeedFile), "cidata", new Dictionary<string, byte[]>
            {
                ["meta-data"] = Encoding.UTF8.GetBytes($"instance-id: vmq-{Guid.NewGuid():N}\nlocal-hostname: {LinuxEasyInstall.HostName(c.Name)}\n"),
                ["user-data"] = Encoding.UTF8.GetBytes(UserData(c, account)),
            });
            var machine = new MachineConfig
            {
                Name = c.Name,
                Guest = new GuestConfig { Os = "linux", OsInfoId = image.OsInfoId, Account = account },
                MemoryMiB = c.MemoryMiB,
                Cpu = new CpuConfig { Cores = c.Cores },
                Firmware = new FirmwareConfig { Kind = FirmwareKind.Uefi },
                Disks = [new DiskConfig { File = "disk0.qcow2", SizeGiB = c.DiskGiB }],
                Nics = [new NicConfig { SshForward = true }],
                Media = [new MediaConfig { Role = MediaRole.CloudInit, File = SeedFile }],
                Notes = $"Made from {image.DisplayName}'s cloud image ({Path.GetFileName(imageFile)}). Account: {account}.",
            };
            MachineStore.Save(machine, Path.Combine(dir, MachineStore.FileName));
            Log.Info($"{c.Name}: made from {Path.GetFileName(imageFile)} in {dir}");
            return (machine, dir);
        }
        catch
        {
            // Nothing half-made is left in the library.
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
            throw;
        }
    }

    public const string SeedFile = "cloud-init.iso";

    /// <summary>
    /// The cloud-init answers: the account (sudo with its password, or without one when only a key is given, as multipass
    /// does), the keys, and the guest agent installed and started (Debian/Ubuntu/Fedora use systemd, Alpine OpenRC).
    /// </summary>
    public static string UserData(CloudChoices c, string account)
    {
        var lines = new List<string>
        {
            "#cloud-config",
            "users:",
            $"  - name: {account}",
            c.Password.Length > 0 ? "    sudo: \"ALL=(ALL) ALL\"" : "    sudo: \"ALL=(ALL) NOPASSWD:ALL\"",
            // Never lock_passwd: a locked account ("!" in shadow) is refused by an SSH server built without PAM even with
            // the right key (Alpine: "Permission denied (publickey)"). With no password the field is "*": no password
            // can match it, yet the account is not locked.
            "    lock_passwd: false",
            $"    passwd: \"{(c.Password.Length > 0 ? Sha512Crypt.Hash(c.Password) : "*")}\"",
        };
        if (c.SshKeys.Count > 0)
        {
            lines.Add("    ssh_authorized_keys:");
            lines.AddRange(c.SshKeys.Select(k => $"      - \"{k.Trim().Replace("\"", "", StringComparison.Ordinal)}\""));
        }

        lines.Add($"ssh_pwauth: {(c.Password.Length > 0 ? "true" : "false")}");
        // D42: the guest's own shared-folder mounter (SELinux keeps Fedora's guest agent from mounting anything).
        lines.Add("write_files:");
        lines.Add($"  - path: {Runtime.SharedFolders.GuestMounterPath}");
        lines.Add("    permissions: '0755'");
        lines.Add("    content: |");
        lines.AddRange(Runtime.SharedFolders.GuestMounter.TrimEnd('\n').Split('\n').Select(l => l.Length == 0 ? "" : "      " + l));
        lines.Add("  - path: /etc/systemd/system/vmqontrol-shares.service");
        lines.Add("    content: |");
        lines.AddRange(Runtime.SharedFolders.GuestMounterUnit.TrimEnd('\n').Split('\n').Select(l => l.Length == 0 ? "" : "      " + l));
        lines.Add("  - path: /etc/local.d/vmqontrol-shares.start");
        lines.Add("    permissions: '0755'");
        lines.Add("    content: |");
        lines.Add("      #!/bin/sh");
        lines.Add($"      exec {Runtime.SharedFolders.GuestMounterPath}");
        if (c.Password.Length == 0)
        {
            // D41: with no password the account cannot sign in on the machine's own screen, so the screen signs it in
            // by itself (only whoever runs the machine on this computer sees it; SSH stays key-only). systemd: an agetty
            // --autologin drop-in for tty1; Alpine's busybox init: tty1 runs `login -f` instead of getty.
            lines.Add("  - path: /etc/systemd/system/getty@tty1.service.d/50-vmqontrol-autologin.conf");
            lines.Add("    content: |");
            lines.Add("      [Service]");
            lines.Add("      ExecStart=");
            lines.Add($"      ExecStart=-/sbin/agetty --autologin {account} --noclear %I $TERM");
        }

        lines.Add("packages: [qemu-guest-agent, sudo]");
        lines.Add("runcmd:");
        lines.Add("  - [sh, -c, 'systemctl enable --now qemu-guest-agent 2>/dev/null || { rc-update add qemu-guest-agent default; rc-service qemu-guest-agent start; }']");
        lines.Add("  - [sh, -c, 'if [ -d /run/systemd/system ]; then systemctl daemon-reload; systemctl enable --now vmqontrol-shares.service; else rc-update add local default; rc-service local start; fi']");
        lines.Add($"  - [sh, -c, 'if [ -x /bin/bash ] && command -v usermod >/dev/null; then usermod -s /bin/bash {account}; fi']");
        if (c.Password.Length == 0)
            lines.Add("  - [sh, -c, 'if [ -d /run/systemd/system ]; then systemctl daemon-reload; systemctl restart getty@tty1; "
                      + $"elif grep -q \"^tty1::\" /etc/inittab; then sed -i \"s|^tty1::.*|tty1::respawn:/bin/login -f {account}|\" /etc/inittab; kill -HUP 1; sleep 1; for p in /proc/[0-9]*; do [ \"$(cat $p/comm 2>/dev/null)\" = getty ] && [ \"$(readlink $p/fd/0)\" = /dev/tty1 ] && kill ${{p#/proc/}}; done; true; fi']");
        return string.Join('\n', lines) + "\n";
    }

    /// <summary>The public keys in ~/.ssh this person would sign in with (the .pub files), offered as the default.</summary>
    public static IReadOnlyList<string> LocalPublicKeys(string? home = null)
    {
        var ssh = Path.Combine(home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
        if (!Directory.Exists(ssh)) return [];
        return [.. Directory.EnumerateFiles(ssh, "*.pub").Order(StringComparer.Ordinal)
            .Select(f => { try { return File.ReadAllText(f).Trim(); } catch (IOException) { return ""; } })
            .Where(k => k.StartsWith("ssh-", StringComparison.Ordinal) || k.StartsWith("ecdsa-", StringComparison.Ordinal) || k.StartsWith("sk-", StringComparison.Ordinal))];
    }

    private static async Task<bool> MatchesAsync(string file, ResolvedCloudImage r, CancellationToken ct)
    {
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        using var hash = IncrementalHash.CreateHash(r.Algorithm);
        var buffer = new byte[1 << 20];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0) hash.AppendData(buffer, 0, read);
        return string.Equals(Convert.ToHexString(hash.GetHashAndReset()), r.Checksum, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<SignatureCheck> CheckedSumsAsync(SigningPublisher publisher, byte[] sums, byte[] signature, string what, CancellationToken ct)
    {
        var file = Path.Combine(Directory.CreateTempSubdirectory("vmqontrol-sums-").FullName, "sums");
        try
        {
            await File.WriteAllBytesAsync(file, sums, ct).ConfigureAwait(false);
            return await Signatures.VerifyDetachedAsync(publisher, signature, file, what, ct).ConfigureAwait(false);
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(file)!, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>Fedora's clear-signed CHECKSUM beside the image ("Fedora-Cloud-45-1.4-x86_64-CHECKSUM"), checked; its hash for the image.</summary>
    private static async Task<(bool Checked, string? Hash)> FedoraSignedHashAsync(string link, string file, CancellationToken ct)
    {
        if (FedoraVersion().Match(file) is not { Success: true } m)
            throw new DownloadFailedException([$"Fedora's image {file} is not named as VM Qontrol expects, so its signed checksum cannot be found."]);
        var url = link[..(link.Length - file.Length)] + $"Fedora-Cloud-{m.Groups[1].Value}-x86_64-CHECKSUM";
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var (check, text) = await Signatures.VerifyClearsignedAsync(Signatures.Fedora, await GetBytesAsync(url, ct).ConfigureAwait(false), "Fedora's checksum list", ct).ConfigureAwait(false);
                if (!check.Checked) return (false, null);
                return (true, Signatures.HashFor(text ?? "", file) ?? throw new DownloadFailedException([$"Fedora's signed checksum list does not list {file}."]));
            }
            catch (HttpRequestException) when (attempt < 3)
            {
                // Another mirror on the next try (download.fedoraproject.org picks one per request).
            }
        }
    }

    private static async Task<byte[]> GetBytesAsync(string url, CancellationToken ct)
    {
        using var response = await Http.GetAsync(url, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    private static async Task<string> GetTextAsync(string url, CancellationToken ct)
    {
        using var response = await Http.GetAsync(url, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    /// <summary>"HASH *name" or "HASH  name" lines (sha256sum / sha512sum); <paramref name="alone"/>: a file holding one hash.</summary>
    internal static string SumsLine(string sums, string name, bool alone = false)
    {
        foreach (var line in sums.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[1].TrimStart('*').Trim() == name || alone && parts.Length >= 1 && IsHex(parts[0])) return parts[0];
        }

        throw new DownloadFailedException([$"The published checksums do not list {name}."]);
    }

    private static bool IsHex(string s) => s.Length >= 64 && s.All(Uri.IsHexDigit);

    private static IEnumerable<string> Links(string html) => Href().Matches(html).Select(m => m.Groups[1].Value);

    [GeneratedRegex("href=\"([^\"?#]+)\"")]
    private static partial Regex Href();

    [GeneratedRegex(@"^Fedora-Cloud-Base-Generic-[0-9.-]+\.x86_64\.qcow2$")]
    private static partial Regex FedoraImage();

    [GeneratedRegex(@"^Fedora-Cloud-Base-Generic-(\d+-[0-9.]+)\.x86_64\.qcow2$")]
    private static partial Regex FedoraVersion();

    [GeneratedRegex(@"^alpine-(\d+\.\d+\.\d+)-x86_64-cloudinit-r(\d+)\.qcow2$")]
    private static partial Regex AlpineImage();

    /// <summary>"Arch-Linux-x86_64-cloudimg-20261215.640028.qcow2": the build's date, then its number.</summary>
    [GeneratedRegex(@"^Arch-Linux-x86_64-cloudimg-(\d{8})\.(\d+)\.qcow2$")]
    private static partial Regex ArchImage();
}
