using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml;

namespace VmQontrol.Core.Media;

/// <summary>An edition inside a Windows installation image (Home, Pro, Education…), by its index in the image.</summary>
public sealed record WindowsEdition(int Index, string Name, string DisplayName, int Build = 0, string EditionId = "");

/// <summary>What a Windows installation disc really holds.</summary>
public sealed record WindowsMediaInfo(int Build, string Branch, string Architecture, string Release, bool Server, IReadOnlyList<WindowsEdition> Editions)
{
    /// <summary>A consumer disc (Home, Pro… together) rather than a volume-license disc (Enterprise, no Home).</summary>
    public bool ConsumerDisc => !Editions.Any(e => e.Name.Contains("Enterprise", StringComparison.OrdinalIgnoreCase))
                                || Editions.Any(e => e.Name.Contains("Home", StringComparison.OrdinalIgnoreCase));

    /// <summary>"Windows 11 (build 26100)" — for the wizard.</summary>
    public string Description => $"Windows {(Server ? "Server " : "")}{ReleaseName} (build {Build})";

    /// <summary>The release as people say it ("7", "Vista", "2008 R2").</summary>
    public string ReleaseName => Release switch { "vista" => "Vista", "2008r2" => "2008 R2", "2012r2" => "2012 R2", _ => Release };

    /// <summary>
    /// The edition the disc was made to install (sources/ei.cfg's EditionID: a "Windows 7 Ultimate" disc still holds
    /// Home Basic to Ultimate); empty when the disc does not say.
    /// </summary>
    public string DefaultEditionId { get; init; } = "";

    /// <summary>The disc is a volume-license one by its own word (sources/ei.cfg).</summary>
    public bool VolumeChannel { get; init; }

    /// <summary>
    /// The disc's own default keys by edition id (sources/product.ini): what Setup itself installs an edition with when
    /// no key is typed. They install and never activate; "gvlk" + the edition id holds a volume-license disc's key.
    /// </summary>
    public IReadOnlyDictionary<string, string> DiscKeys { get; init; } = new Dictionary<string, string>();

    /// <summary>The disc's own key for an edition (see <see cref="DiscKeys"/>), or empty.</summary>
    public string DiscKeyFor(string editionId)
    {
        if (editionId.Length == 0) return "";
        if (VolumeChannel && DiscKeys.TryGetValue("gvlk" + editionId, out var volume)) return volume;
        return DiscKeys.TryGetValue(editionId, out var key) ? key : "";
    }

    /// <summary>The edition a wizard starts on: the one the disc was made for, else Pro, else the first.</summary>
    public WindowsEdition? DefaultEdition =>
        (DefaultEditionId.Length > 0 ? Editions.FirstOrDefault(e => e.EditionId.Equals(DefaultEditionId, StringComparison.OrdinalIgnoreCase)) : null)
        ?? Editions.FirstOrDefault(e => e.DisplayName.EndsWith(" Pro", StringComparison.Ordinal))
        ?? Editions.FirstOrDefault();
}

/// <summary>
/// Names the exact Windows release on a disc. Windows 10 and 11 discs share one volume label, so osinfo-db (and
/// libosinfo's own osinfo-detect) cannot tell them apart; the build number in sources/idwbinfo.txt can. The editions
/// come from the install image's XML catalog, which a WIM or ESD file keeps uncompressed after its header.
/// </summary>
public static class WindowsMedia
{
    /// <summary>
    /// Microsoft's discs carry UDF; discs VM Qontrol builds from Microsoft's download (and many remastered ones) carry
    /// ISO 9660 + Joliet only, so both filesystems are read.
    /// </summary>
    public static WindowsMediaInfo? Inspect(string isoFile)
    {
        using (var udf = UdfReader.Open(isoFile))
        {
            if (udf is not null && Inspect(udf) is { } found) return found;
        }

        using var iso = IsoFiles.Open(isoFile);
        return iso is null ? null : Inspect((p, limit) => iso.Read(p, limit), iso.ReadAt);
    }

    public static WindowsMediaInfo? Inspect(UdfReader udf) => Inspect((p, limit) => udf.ReadFile(p, limit), udf.ReadAt);

    /// <summary>The same from any reader of the disc's files (tests hand in a table of files).</summary>
    internal static WindowsMediaInfo? Inspect(Func<string, int, byte[]?> readFile, Func<string, long, int, byte[]?> readAt)
    {
        if (readFile("sources/idwbinfo.txt", 64 * 1024) is not { } info) return null;
        var fields = Encoding.ASCII.GetString(info).Split('\n').Select(l => l.Trim().Split('=', 2)).Where(p => p.Length == 2)
            .ToDictionary(p => p[0].Trim(), p => p[1].Trim(), StringComparer.OrdinalIgnoreCase);
        var editions = Editions(readAt, "sources/install.wim") ?? Editions(readAt, "sources/install.esd") ?? [];
        // The image catalog names the exact build; the branch is the fallback (Windows 10 22H2's file has no build at all).
        var build = editions.Select(e => e.Build).FirstOrDefault(b => b > 0);
        if (build == 0 && int.TryParse(fields.GetValueOrDefault("BuildBuild"), NumberStyles.None, CultureInfo.InvariantCulture, out var stated)) build = stated;
        if (build == 0) build = BranchBuild(fields.GetValueOrDefault("BuildBranch") ?? "");
        if (build == 0) return null;
        var server = editions.Any(e => e.Name.Contains("Server", StringComparison.OrdinalIgnoreCase));
        var release = server ? ServerRelease(build) : build >= 22000 ? "11" : build >= 10240 ? "10" : build >= 9600 ? "8.1" : build >= 9200 ? "8" : build >= 7600 ? "7" : "vista";
        var marker = EditionMarker(readFile("sources/ei.cfg", 4096));
        return new WindowsMediaInfo(build, fields.GetValueOrDefault("BuildBranch") ?? "", fields.GetValueOrDefault("BuildArch") ?? "", release, server, editions)
        {
            DefaultEditionId = marker.EditionId,
            VolumeChannel = marker.Volume,
            DiscKeys = ParseDiscKeys(readFile("sources/product.ini", 64 * 1024)),
        };
    }

    /// <summary>sources/ei.cfg: a section name on one line, its value on the next ([EditionID], [Channel], [VL]).</summary>
    public static (string EditionId, bool Volume) EditionMarker(byte[]? file)
    {
        if (file is null) return ("", false);
        var lines = Encoding.ASCII.GetString(file).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        string Value(string section)
        {
            var at = lines.FindIndex(l => l.Equals("[" + section + "]", StringComparison.OrdinalIgnoreCase));
            return at >= 0 && at + 1 < lines.Count && !lines[at + 1].StartsWith('[') ? lines[at + 1] : "";
        }

        var edition = Value("EditionID");
        return (edition.All(char.IsAsciiLetterOrDigit) ? edition : "", Value("Channel").Equals("Volume", StringComparison.OrdinalIgnoreCase) || Value("VL") == "1");
    }

    /// <summary>sources/product.ini: "EditionId=XXXXX-XXXXX-XXXXX-XXXXX-XXXXX" lines; anything else in the file is left out.</summary>
    public static IReadOnlyDictionary<string, string> ParseDiscKeys(byte[]? file)
    {
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (file is null) return keys;
        foreach (var line in Encoding.ASCII.GetString(file).Split('\n'))
        {
            var parts = line.Trim().Split('=', 2);
            if (parts.Length != 2) continue;
            var (name, key) = (parts[0].Trim(), parts[1].Trim().ToUpperInvariant());
            if (name.Length == 0 || !name.All(char.IsAsciiLetterOrDigit)) continue;
            var groups = key.Split('-');
            if (groups.Length == 5 && groups.All(g => g.Length == 5 && g.All(char.IsAsciiLetterOrDigit))) keys[name] = key;
        }

        return keys;
    }

    /// <summary>The first build of each Windows development branch, for discs whose catalog cannot be read.</summary>
    public static int BranchBuild(string branch) => branch.Split('_')[0].ToLowerInvariant() switch
    {
        "th1" => 10240,
        "th2" => 10586,
        "rs1" => 14393,
        "rs2" => 15063,
        "rs3" => 16299,
        "rs4" => 17134,
        "rs5" => 17763,
        "19h1" => 18362,
        "vb" => 19041,
        "co" => 22000,
        "ni" => 22621,
        "ge" => 26100,
        _ => 0,
    };

    private static string ServerRelease(int build) => build switch
    {
        >= 26100 => "2025",
        >= 20348 => "2022",
        >= 17763 => "2019",
        >= 14393 => "2016",
        >= 9600 => "2012r2",
        >= 9200 => "2012",
        >= 7600 => "2008r2",
        >= 6001 => "2008",
        _ => "",
    };

    /// <summary>The editions in a WIM/ESD image, from the XML resource its header points at.</summary>
    public static IReadOnlyList<WindowsEdition>? Editions(UdfReader udf, string path) => Editions(udf.ReadAt, path);

    /// <summary>The editions in a WIM/ESD file on this computer (a download, before it becomes a disc).</summary>
    public static IReadOnlyList<WindowsEdition>? EditionsInFile(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.RandomAccess);
        return Editions((_, offset, count) =>
        {
            if (offset < 0 || offset + count > stream.Length) return null;
            var bytes = new byte[count];
            stream.Position = offset;
            stream.ReadExactly(bytes);
            return bytes;
        }, file);
    }

    private static IReadOnlyList<WindowsEdition>? Editions(Func<string, long, int, byte[]?> readAt, string path)
    {
        if (readAt(path, 0, 208) is not { } header || !header.AsSpan(0, 5).SequenceEqual("MSWIM"u8)) return null;
        // The XML data resource header: 7-byte size + flags, then the offset.
        var size = (long)(BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(72)) & 0x00FF_FFFF_FFFF_FFFF);
        var offset = (long)BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(80));
        if (size <= 0 || size > 8 * 1024 * 1024 || readAt(path, offset, (int)size) is not { } xmlBytes) return null;
        return ParseCatalog(Encoding.Unicode.GetString(xmlBytes).TrimStart('﻿'));
    }

    public static IReadOnlyList<WindowsEdition> ParseCatalog(string xml)
    {
        var doc = new XmlDocument { XmlResolver = null };
        doc.LoadXml(xml);
        var editions = new List<WindowsEdition>();
        foreach (XmlElement image in doc.SelectNodes("/WIM/IMAGE")!)
        {
            if (!int.TryParse(image.GetAttribute("INDEX"), NumberStyles.None, CultureInfo.InvariantCulture, out var index)) continue;
            var name = image.SelectSingleNode("NAME")?.InnerText.Trim() ?? "";
            var display = image.SelectSingleNode("DISPLAYNAME")?.InnerText.Trim() is { Length: > 0 } d ? d : name;
            int.TryParse(image.SelectSingleNode("WINDOWS/VERSION/BUILD")?.InnerText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var build);
            editions.Add(new WindowsEdition(index, name, display, build, image.SelectSingleNode("WINDOWS/EDITIONID")?.InnerText.Trim() ?? ""));
        }

        return editions;
    }
}
