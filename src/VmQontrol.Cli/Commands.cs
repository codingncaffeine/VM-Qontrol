using System.Globalization;
using VmQontrol.Core;
using VmQontrol.Core.Hosts;
using VmQontrol.Core.Install;
using VmQontrol.Core.Import;
using VmQontrol.Core.Library;
using VmQontrol.Core.Machines;
using VmQontrol.Core.Media;
using VmQontrol.Core.OsInfo;
using VmQontrol.Core.Qemu;
using VmQontrol.Core.Runtime;

namespace VmQontrol.Cli;

/// <summary>The <c>vmq</c> commands. Output goes to the writers passed in, so tests read exactly what a user sees.</summary>
internal static class Commands
{
    public const string Usage = """
        Usage: vmq <command> [options]

          list [FOLDER]       List the machines in a library folder (default: the library).
          inspect MACHINE     Show a machine's settings, anything missing, and the QEMU command it would start.
                              MACHINE is a quickemu .conf, a vm.json, a machine folder, or a name in the library.
          detect FILE.iso     Name the operating system on an installer disc.
          create NAME [--iso FILE] [--os OS] [--disk-gib N] [--memory-mib N] [--cores N] [--bios|--uefi] [--tpm] [--[no-]secure-boot]
                 [--easy-install --user NAME [--password-file FILE|-] [--edition N] [--key KEY] [--lean] [--drivers virtio-win.iso] [--first-logon CMD]]
                              Make a new machine in the library (the system is detected from --iso when --os is left out).
                              The firmware is the one the system installs on (BIOS for Windows 7 and older, UEFI for
                              current systems) unless --bios or --uefi says otherwise; --edition defaults to the one
                              the disc was made for.
                              --easy-install installs Windows, Ubuntu, Fedora/RHEL or Debian with no questions
                              (Linux needs a password; --power-off-when-done stops the machine after installing).
                              --password-file reads the account's password from FILE, or from standard input with "-";
                              --password P still works, but every user of this computer can read it in the process list.
                              --lean (Windows) removes the bundled promotions, games and ads while installing.
          create NAME --cloud IMAGE [--user NAME] [--password-file FILE|-] [--ssh-key FILE.pub] [--disk-gib N] [--memory-mib N] [--cores N]
                              A ready machine from a distribution's cloud image in seconds, no installer: the account
                              (your ~/.ssh keys unless --ssh-key; a password too with --password-file), guest tools,
                              SSH. 'vmq cloud-images' lists the images.
          cloud-images        List the cloud images 'create --cloud' can use.
          template MACHINE [--undo]
                              Make a machine that is off into a template (never started, only cloned), or back.
          clone MACHINE NEW [--linked]
                              Copy a machine that is off. --linked shares its disks as they are now instead of copying
                              them (seconds, almost no space); both machines keep their own changes from then on.
          start MACHINE [--headless] [--paused]
                              Power the machine on. With a screen, the viewer opens.
          status MACHINE      Whether the machine is running, its process and its SSH port.
          shutdown MACHINE    Ask the guest to shut down (the power button).
          poweroff MACHINE    Turn the machine off at once (unsaved work in the guest is lost).
          suspend MACHINE     Save the running machine's state to its folder and turn it off; start carries on from it.
          keep-changes / discard-changes MACHINE
                              For a machine whose changes are not kept at power off (Settings → Hard disks): write the
                              last session's changes into its disks, or throw them away.
          discard-suspended MACHINE
                              Throw the saved state away: the next start begins afresh, as after a power cut.
          open-disk MACHINE [--disk N] [--write]
                              Open the machine's disk on this computer (read-only unless --write) and print where its
                              files are; the machine must be off (a suspended one opens read-only). Needs libguestfs.
          close-disk MACHINE  Close its opened disks; the machine can start again.
          pause / resume / reset MACHINE
          screenshot MACHINE FILE.png
          exec MACHINE PROGRAM [ARG...]
                              Run a program inside the guest and print what it printed (needs the guest agent; Windows'
                              agent runs programs only when allowed). The exit code is the program's.
          share MACHINE FOLDER [--read-only] [--name NAME] / unshare MACHINE NAME|FOLDER
                      Share a folder of this computer with the machine, from its next power on. It appears in the
                      machine by itself once the guest tools answer: /mnt/shared/NAME in Linux, a drive named after
                      the folder in Windows; every start after that mounts it again.
          apps MACHINE on|off|list
                              Windows apps as windows (Pro, Enterprise, Education): on lets Windows' programs out over
                              Remote Desktop, off turns that off again; list reads Windows' Start menu with its icons.
          apps MACHINE open APP [--password-stdin]
                              Open a Windows program (a name or id from list) as its own window here, through FreeRDP 3.
                              The password comes from the keyring or an Easy Install machine's answer disc, else stdin.
          apps MACHINE start "COMMAND LINE"
                              Start a command line in the Windows apps session already open.
          copy-to MACHINE FILE GUEST-PATH / copy-from MACHINE GUEST-PATH FILE
                              Copy a file into or out of the guest through its agent, with no shared folder or network.
          cable MACHINE on|off
                              Plug the machine's network cable in or pull it out while it runs.
          capture MACHINE FILE.pcap / capture MACHINE --stop
                              Write every packet of the machine's network adapter to a file Wireshark opens.
          import FILE [--name NAME]
                      Copy a machine from VMware (.vmx), VirtualBox (.vbox), an OVF appliance (.ovf, .ova), libvirt
                      (.xml), a disk on its own, or a VM Qontrol export (.tar) into the library. The original is only read.
          support FILE.tar.gz Collect what someone helping you needs (system, QEMU, checks, logs, machine settings) into
                              one file, with your home folder, user name, notes and account names left out.
          doctor              Check this computer: what VM Qontrol needs, what is missing, and the command that installs it.
          version             Print the version and license.
          help                Show this help.

        list, inspect and detect only read. MACHINE is a name in the library, a vm.json, a machine folder or a quickemu .conf.
        VMQONTROL_HOME=DIR keeps every setting, log and machine under DIR instead of the usual folders.
        """;

    public static int Run(string[] args, TextWriter output, TextWriter error, QontrolPaths? paths = null, Func<HostCapabilities>? host = null)
    {
        paths ??= QontrolPaths.ForCurrentUser();
        host ??= () => HostProbe.Probe();
        var command = args.Length == 0 ? "help" : args[0];
        try
        {
            switch (command)
            {
                case Core.Runtime.SegmentServer.Argument:
                    // A private segment's address server, started by the first machine on it (never typed by hand).
                    paths.EnsureCreated();
                    Log.Minimum = LogLevel.Info; // a server of its own: its log is all there is to read
                    Log.Initialize("vmq-segment", paths.Logs);
                    return Core.Runtime.SegmentServer.Main(paths, args);
                case Core.Runtime.ShutdownGuard.Argument:
                    // Saves the running machines if this computer shuts down, started with the first (never typed by hand).
                    paths.EnsureCreated();
                    Log.Minimum = LogLevel.Info;
                    Log.Initialize("vmq-guard", paths.Logs);
                    return Core.Runtime.ShutdownGuard.Main(paths);
                case Core.Runtime.SharedFolders.Argument:
                    // Sets a machine's shared folders up inside its guest, started at power on (never typed by hand).
                    paths.EnsureCreated();
                    Log.Minimum = LogLevel.Info;
                    Log.Initialize("vmq-shares", paths.Logs);
                    return Core.Runtime.SharedFolders.Main(paths, args);
                case "version" or "--version" or "-V":
                    output.WriteLine($"vmq {BuildInfo.Stamp}");
                    output.WriteLine(BuildInfo.License);
                    return 0;
                case "help" or "--help" or "-h":
                    output.WriteLine(Usage);
                    return 0;
                case "import" when args.Length > 1:
                    return Import(args, paths, output, error);
                case "support" when args.Length > 1:
                {
                    var bundle = Path.GetFullPath(args[1]);
                    var probed = host();
                    var included = Core.Hosts.SupportBundle.Create(bundle, paths, probed, Core.Hosts.Doctor.Run(probed, Core.Hosts.Doctor.DetectThisDistro(), AppSettings.Load(paths).LibraryRoots[0]));
                    output.WriteLine($"Saved {bundle} ({included.Count} files; nothing personal: read it with tar -tzf before sending).");
                    return 0;
                }
                case "doctor":
                    return Doctor(paths, host(), output);
                case "list":
                    return List(args.Length > 1 ? [args[1]] : AppSettings.Load(paths).LibraryRoots, paths, output);
                case "inspect" when args.Length > 1:
                    return Inspect(args[1], paths, host(), output, error);
                case "detect" when args.Length > 1:
                    return Detect(args[1], output, error);
                case "cloud-images":
                    foreach (var image in Core.Downloads.CloudImages.All) output.WriteLine($"{image.Id,-14} {image.DisplayName,-18} {image.Summary}");
                    return 0;
                case "create" when args.Length > 1 && args.Contains("--cloud"):
                    return CreateFromCloud(args[1..], paths, output, error);
                case "create" when args.Length > 1:
                    return Create(args[1..], paths, host, output, error);
                case "template" when args.Length > 1:
                    return Template(args[1], !args.Contains("--undo"), paths, output, error);
                case "share" when args.Length > 2:
                    return Share(args[1], args[2], args.Contains("--read-only"), (Array.IndexOf(args, "--name") is var ni and >= 0 && ni + 1 < args.Length ? args[ni + 1] : null), paths, output, error);
                case "unshare" when args.Length > 2:
                    return Unshare(args[1], args[2], paths, output, error);
                case "clone" when args.Length > 2:
                    return Clone(args[1], args[2], args.Contains("--linked"), paths, output, error);
                case "start" when args.Length > 1:
                    return Start(args[1], args.Contains("--headless"), args.Contains("--paused"), paths, host, output, error);
                case "status" when args.Length > 1:
                    return Control(args[1], paths, output, error, async r =>
                    {
                        output.WriteLine($"{r.Name}: {await MachineRunner.StatusAsync(r).ConfigureAwait(false)} (process {r.Pid}){(r.SshPort is { } p && Resolve(args[1], paths)?.Machine is { } sm ? $", SSH: {sm.Guest.SshCommand(p)}" : "")}");
                        // The guest's own addresses, when its agent answers (it is absent until guest tools are installed).
                        var addresses = await new GuestAgentClient(r.Paths.Agent).AddressesAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                        if (addresses is { Count: > 0 }) output.WriteLine($"  Guest addresses: {string.Join(", ", addresses.Select(a => $"{a.Address} ({a.Interface})"))}");
                        else if (addresses is null) output.WriteLine("  Guest agent: not answering (install the guest tools to see the guest's address)");
                        if (SharedFolders.ReadReport(r.Paths) is { } shares)
                        {
                            output.WriteLine($"  Shared folders: {shares.Summary}");
                            foreach (var sh in shares.Shares) output.WriteLine($"    {sh.Name}: {sh.Where ?? sh.Problem}");
                        }
                    }, notRunning: 0);
                case "shutdown" when args.Length > 1:
                    return Control(args[1], paths, output, error, r => MachineRunner.ShutDownAsync(r));
                case "poweroff" when args.Length > 1:
                    return Control(args[1], paths, output, error, async r =>
                    {
                        await MachineRunner.PowerOffAsync(r).ConfigureAwait(false);
                        await MachineRunner.WaitForExitAsync(r, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                        // Clears the runtime folder the machine left.
                        if (Resolve(args[1], paths) is { Machine: { } stopped } stoppedEntry)
                        {
                            MachineRunner.Find(stopped, paths);
                            if (stopped.OnPowerOff == DiscardMode.Discard && DiscardSession.Exists(stoppedEntry.Directory))
                            {
                                DiscardSession.Discard(stoppedEntry.Directory);
                                output.WriteLine($"{stopped.Name}: this session's changes were discarded.");
                            }
                            else if (DiscardSession.Exists(stoppedEntry.Directory))
                                output.WriteLine($"{stopped.Name}: this session's changes wait: 'vmq keep-changes {args[1]}' writes them into its disks, 'vmq discard-changes {args[1]}' throws them away.");
                        }
                    });
                case "suspend" when args.Length > 1:
                    return Control(args[1], paths, output, error, async r =>
                    {
                        await MachineSuspend.SuspendAsync(r, new Progress<string>(output.WriteLine)).ConfigureAwait(false);
                        output.WriteLine($"{r.Name} is suspended; 'vmq start {args[1]}' carries on from here.");
                    });
                case "keep-changes" or "discard-changes" when args.Length > 1:
                {
                    var entry = Resolve(args[1], paths);
                    if (entry?.Machine is not { } sm)
                    {
                        error.WriteLine($"vmq: no machine called '{args[1]}'.");
                        return 1;
                    }

                    if (MachineRunner.Find(sm, paths) is not null)
                    {
                        error.WriteLine($"{sm.Name} is running; power it off first.");
                        return 1;
                    }

                    if (MachineSuspend.IsSuspended(entry.Directory) || !DiscardSession.Exists(entry.Directory))
                    {
                        error.WriteLine(MachineSuspend.IsSuspended(entry.Directory) ? $"{sm.Name} is suspended in the middle of its session; resume it and power it off first." : $"{sm.Name} has no changes waiting.");
                        return 1;
                    }

                    if (command == "keep-changes") DiscardSession.KeepAsync(sm, entry.Directory).GetAwaiter().GetResult();
                    else DiscardSession.Discard(entry.Directory);
                    output.WriteLine(command == "keep-changes" ? $"{sm.Name}: the changes are written into its disks." : $"{sm.Name}: the changes are thrown away.");
                    return 0;
                }
                case "open-disk" or "close-disk" when args.Length > 1:
                {
                    var entry = Resolve(args[1], paths);
                    if (entry?.Machine is not { } dm)
                    {
                        error.WriteLine($"vmq: no machine called '{args[1]}'.");
                        return 1;
                    }

                    try
                    {
                        if (command == "close-disk")
                        {
                            var open = DiskOpener.OpenFor(paths, dm.Id);
                            foreach (var d in open) DiskOpener.CloseAsync(paths, d).GetAwaiter().GetResult();
                            output.WriteLine(open.Count == 0 ? $"{dm.Name} has no disk open." : $"{dm.Name}: its disk is closed; the machine can start.");
                            return 0;
                        }

                        var at = Array.IndexOf(args, "--disk");
                        var n = at > 0 && at + 1 < args.Length && int.TryParse(args[at + 1], out var v) ? v : 1;
                        var opened = DiskOpener.OpenAsync(dm, entry.Directory, paths, n - 1, args.Contains("--write")).GetAwaiter().GetResult();
                        output.WriteLine($"{dm.Name}: disk {n} is open {(opened.Writable ? "for writing" : "read-only")} at {opened.MountPoint}");
                        output.WriteLine($"'vmq close-disk {args[1]}' closes it; the machine cannot start until then.");
                        return 0;
                    }
                    catch (DiskOpenException ex)
                    {
                        error.WriteLine(ex.Message);
                        return 1;
                    }
                }
                case "discard-suspended" when args.Length > 1:
                    return DiscardSuspended(args[1], paths, output, error);
                case "pause" when args.Length > 1:
                    return Control(args[1], paths, output, error, r => MachineRunner.PauseAsync(r));
                case "resume" when args.Length > 1:
                    return Control(args[1], paths, output, error, r => MachineRunner.ResumeAsync(r));
                case "reset" when args.Length > 1:
                    return Control(args[1], paths, output, error, r => MachineRunner.ResetAsync(r));
                case "screenshot" when args.Length > 2:
                    return Control(args[1], paths, output, error, async r =>
                    {
                        await MachineRunner.ScreenshotAsync(r, args[2]).ConfigureAwait(false);
                        output.WriteLine($"Saved {Path.GetFullPath(args[2])}");
                    });
                case "exec" when args.Length > 2:
                {
                    var code = 0;
                    var rc = Control(args[1], paths, output, error, async r =>
                    {
                        var agent = new GuestAgentClient(r.Paths.Agent);
                        var result = await agent.ExecAsync(args[2], args[3..], null, TimeSpan.FromMinutes(10)).ConfigureAwait(false);
                        if (result is null)
                        {
                            error.WriteLine($"vmq exec: {agent.LastError ?? "the guest agent refused"}");
                            code = 1;
                            return;
                        }

                        output.Write(result.Output);
                        error.Write(result.Errors);
                        if (result.TimedOut) error.WriteLine("vmq exec: the program was still running after 10 minutes; it carries on in the guest.");
                        code = result.ExitCode ?? 124;
                    });
                    return rc != 0 ? rc : code;
                }
                case "apps" when args.Length > 2 && args[2] is "on" or "off":
                {
                    var code = 0;
                    var rc = Control(args[1], paths, output, error, async r =>
                    {
                        var ready = await VmQontrol.Core.WindowsApps.WindowsAppsSetup.PrepareAsync(new GuestAgentClient(r.Paths.Agent), CancellationToken.None, undo: args[2] == "off").ConfigureAwait(false);
                        if (!ready.Ready)
                        {
                            error.WriteLine($"vmq apps: {ready.Why}");
                            code = 1;
                            return;
                        }

                        output.WriteLine(args[2] == "off" ? $"{r.Name}: Windows apps are off (Remote Desktop is off again)." : $"{r.Name}: {ready.Product} lets its programs out as windows (certificate {ready.CertificateSha256}; signed in: {ready.SignedIn ?? "nobody"}).");
                    });
                    return rc != 0 ? rc : code;
                }
                case "apps" when args.Length > 3 && args[2] == "start":
                {
                    var code = 0;
                    var rc = Control(args[1], paths, output, error, async r =>
                    {
                        var agent = new GuestAgentClient(r.Paths.Agent);
                        var why = await VmQontrol.Core.WindowsApps.WindowsAppsSession.EnsureLauncherAsync(agent, CancellationToken.None).ConfigureAwait(false)
                            ?? await VmQontrol.Core.WindowsApps.WindowsAppsSession.RunAsync(agent, args[3], null, CancellationToken.None).ConfigureAwait(false);
                        if (why is not null) { error.WriteLine($"vmq apps: {why}"); code = 1; }
                    });
                    return rc != 0 ? rc : code;
                }
                case "apps" when args.Length > 2 && args[2] == "list":
                {
                    var code = 0;
                    var rc = Control(args[1], paths, output, error, async r =>
                    {
                        var agent = new GuestAgentClient(r.Paths.Agent);
                        var ready = await VmQontrol.Core.WindowsApps.WindowsAppsSetup.PrepareAsync(agent, CancellationToken.None).ConfigureAwait(false);
                        var (apps, why) = ready.Ready
                            ? await VmQontrol.Core.WindowsApps.WindowsAppsCatalog.RefreshAsync(agent, r.MachineDirectory, ready.SignedIn ?? "Users", CancellationToken.None).ConfigureAwait(false)
                            : (null, ready.Why);
                        if (apps is null) { error.WriteLine($"vmq apps: {why}"); code = 1; return; }
                        foreach (var app in apps) output.WriteLine($"{app.Slug}  {app.Name}  ({app.Program ?? app.Id}){(app.Icon is null ? "  [no icon]" : "")}");
                        output.WriteLine($"{apps.Count} programs.");
                    });
                    return rc != 0 ? rc : code;
                }
                case "apps" when args.Length > 3 && args[2] == "open":
                {
                    var entry = Resolve(args[1], paths);
                    var code = 0;
                    var rc = Control(args[1], paths, output, error, async r =>
                    {
                        if (entry?.Machine is not { } config) return;
                        var apps = VmQontrol.Core.WindowsApps.WindowsAppsCatalog.Read(entry.Directory);
                        var want = args[3];
                        var app = apps.FirstOrDefault(a => a.Slug == want || a.Id.Equals(want, StringComparison.OrdinalIgnoreCase))
                            ?? apps.FirstOrDefault(a => a.Name.Equals(want, StringComparison.OrdinalIgnoreCase))
                            ?? (want.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? new VmQontrol.Core.WindowsApps.WindowsApp(want, System.IO.Path.GetFileNameWithoutExtension(want), want, null) : null);
                        if (app is null)
                        {
                            error.WriteLine($"vmq apps: {config.Name} has no program '{want}' in its list ({(apps.Count == 0 ? $"run 'vmq apps {args[1]} list' first" : "names and ids are in 'vmq apps " + args[1] + " list'")}).");
                            code = 1;
                            return;
                        }

                        var fromStdin = args.Contains("--password-stdin");
                        var result = await VmQontrol.Core.WindowsApps.WindowsAppsPasswords.OpenAsync(config, entry.Directory, paths, r, app, (account, refused, _) =>
                            Task.FromResult(fromStdin && !refused ? Console.In.ReadLine() : null), CancellationToken.None).ConfigureAwait(false);
                        if (result.Opened)
                        {
                            output.WriteLine($"{config.Name}: {app.Name} is open.");
                            if (result.Kept is { } kept) output.WriteLine(kept.Length == 0 ? "The Windows password is kept in this desktop's keyring." : $"The Windows password was not kept: {kept}.");
                        }
                        else
                        {
                            error.WriteLine($"vmq apps: {result.Why}{(result.PasswordRefused || result.Why == "No password was given." ? " Give it with --password-stdin." : "")}");
                            code = 1;
                        }
                    });
                    return rc != 0 ? rc : code;
                }
                case "copy-to" when args.Length > 3:
                    return CopyGuest(args[1], args[2], args[3], toGuest: true, paths, output, error);
                case "copy-from" when args.Length > 3:
                    return CopyGuest(args[1], args[3], args[2], toGuest: false, paths, output, error);
                case "cable" when args.Length > 2 && args[2] is "on" or "off":
                    return Control(args[1], paths, output, error, async r =>
                    {
                        await using var qmp = await QmpClient.ConnectAsync(r.Paths.Control, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                        await LiveNetwork.SetCableAsync((c, a) => qmp.ExecuteAsync(c, a), r.Paths, args[2] == "on").ConfigureAwait(false);
                        output.WriteLine(args[2] == "on" ? $"{r.Name}: the network cable is plugged in." : $"{r.Name}: the network cable is out; the guest sees no network until 'vmq cable {args[1]} on'.");
                    });
                case "capture" when args.Length > 2:
                    return Control(args[1], paths, output, error, async r =>
                    {
                        await using var qmp = await QmpClient.ConnectAsync(r.Paths.Control, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                        if (args[2] == "--stop")
                        {
                            var file = LiveNetwork.CapturePath(r.Paths);
                            await LiveNetwork.StopCaptureAsync((c, a) => qmp.ExecuteAsync(c, a), r.Paths).ConfigureAwait(false);
                            output.WriteLine(file is null ? $"{r.Name}: the capture stopped." : $"{r.Name}: the capture stopped; {file} is complete.");
                            return;
                        }

                        await LiveNetwork.StartCaptureAsync((c, a) => qmp.ExecuteAsync(c, a), r.Paths, args[2]).ConfigureAwait(false);
                        output.WriteLine($"{r.Name}: capturing into {Path.GetFullPath(args[2])}; 'vmq capture {args[1]} --stop' finishes the file.");
                    });
                case "inspect" or "detect" or "create" or "clone" or "share" or "unshare" or "template" or "start" or "status" or "shutdown" or "poweroff" or "suspend" or "discard-suspended" or "pause" or "resume" or "reset" or "screenshot" or "exec" or "copy-to" or "copy-from" or "cable" or "capture":
                    error.WriteLine($"vmq {command}: something is missing ({(command == "detect" ? "the disc image" : command == "screenshot" ? "the machine and the file" : command == "exec" ? "the machine and the program" : command is "copy-to" or "copy-from" ? "the machine and both files" : command == "cable" ? "the machine and on or off" : command == "capture" ? "the machine and the file, or --stop" : command == "clone" ? "the machine and the new name" : command is "share" or "unshare" ? "the machine and the folder" : command == "create" ? "the name" : "the machine")}). Run 'vmq help' for the list.");
                    return 2;
                default:
                    error.WriteLine($"vmq: unknown command '{command}'. Run 'vmq help' for the list.");
                    return 2;
            }
        }
        catch (StartRefusedException ex)
        {
            foreach (var reason in ex.Reasons) error.WriteLine($"vmq {command}: {reason}");
            return 1;
        }
        catch (QmpException ex)
        {
            error.WriteLine($"vmq {command}: {ex.Message}");
            return 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Net.Sockets.SocketException)
        {
            error.WriteLine($"vmq {command}: {ex.Message}");
            return 1;
        }
    }

    /// <summary>Every library folder the app shows (Preferences → Library), not only ~/VMs.</summary>
    private static int List(IReadOnlyList<string> roots, QontrolPaths paths, TextWriter output)
    {
        var entries = roots.SelectMany(r => LibraryScanner.Scan(r, paths.State)).ToList();
        if (entries.Count == 0)
        {
            output.WriteLine($"No machines in {string.Join(", ", roots)}.");
            return 0;
        }

        foreach (var e in entries)
        {
            var name = e.Machine?.Name ?? System.IO.Path.GetFileName(e.Path);
            var guest = e.Machine is { } m ? $"{m.Guest.Os}{(m.Guest.Release.Length > 0 ? " " + m.Guest.Release : "")}" : "unreadable";
            var problems = LibraryScanner.MissingFiles(e).Count;
            output.WriteLine($"{name,-28} {guest,-18} {(e.Kind == MachineKind.Quickemu ? "quickemu" : "vm qontrol"),-10} {(problems > 0 ? $"{problems} problem(s)" : "ready")}");
        }

        return 0;
    }

    private static int Inspect(string target, QontrolPaths paths, HostCapabilities host, TextWriter output, TextWriter error)
    {
        var entry = Resolve(target, paths);
        if (entry?.Machine is not { } m)
        {
            error.WriteLine(entry?.Error is { } why ? $"vmq inspect: {why}" : $"vmq inspect: no machine called '{target}'.");
            return 1;
        }

        output.WriteLine($"{m.Name}  ({(entry.Kind == MachineKind.Quickemu ? "quickemu machine, read in place" : "VM Qontrol machine")})");
        output.WriteLine($"  Guest:     {m.Guest.Os}{(m.Guest.Release.Length > 0 ? " " + m.Guest.Release : "")}");
        output.WriteLine($"  Folder:    {entry.Directory}");
        foreach (var note in entry.Notes) output.WriteLine($"  Note:      {note}");
        var problems = LibraryScanner.MissingFiles(entry);
        foreach (var p in problems) output.WriteLine($"  Problem:   {p}");

        var diskPath = m.Disks.Count > 0 ? (System.IO.Path.IsPathRooted(m.Disks[0].File) ? m.Disks[0].File : System.IO.Path.Combine(entry.Directory, m.Disks[0].File)) : "";
        var launch = QemuCommandBuilder.Build(m, new LaunchContext
        {
            Host = host,
            MachineDirectory = entry.Directory,
            Runtime = new RuntimePaths(paths.RuntimeFor(m.Id)),
            SystemDiskUsed = DiskState.IsUsed(diskPath),
        });
        output.WriteLine($"  Memory:    {QemuCommandBuilder.MemoryArg(launch.MemoryMiB)}   Cores: {launch.Cores.ToString(CultureInfo.InvariantCulture)}");
        foreach (var w in launch.Warnings) output.WriteLine($"  Warning:   {w}");
        foreach (var e in launch.Errors) output.WriteLine($"  Cannot start: {e}");
        output.WriteLine("  Command:");
        output.WriteLine("    qemu-system-x86_64 \\");
        for (var i = 0; i < launch.Args.Count; i++)
        {
            var a = launch.Args[i];
            var next = i + 1 < launch.Args.Count && !launch.Args[i + 1].StartsWith('-') ? launch.Args[++i] : null;
            output.WriteLine($"      {a}{(next is null ? "" : " " + Quote(next))}{(i + 1 < launch.Args.Count ? " \\" : "")}");
        }

        return problems.Count > 0 || launch.Errors.Count > 0 ? 3 : 0;
    }

    private static int Detect(string file, TextWriter output, TextWriter error)
    {
        var iso = IsoVolume.Read(file);
        if (iso is null)
        {
            error.WriteLine($"vmq detect: {file} is not a disc image.");
            return 1;
        }

        output.WriteLine($"Volume:    {iso.VolumeId}{(iso.Bootable ? "  (bootable)" : "")}");
        if (iso.PublisherId.Length > 0) output.WriteLine($"Publisher: {iso.PublisherId}");
        // Windows discs say exactly which release and editions they hold, beyond what their label can; a disc built from Microsoft's
        // download has a label osinfo-db does not know, so the disc itself is read first.
        if (WindowsMedia.Inspect(file) is { } windows)
        {
            output.WriteLine($"System:    {windows.Description}, {windows.Architecture}");
            foreach (var e in windows.Editions) output.WriteLine($"  Edition {e.Index}: {e.DisplayName}");
            output.WriteLine($"Profile:   {(windows.Server ? "windows-server" : "windows")} {windows.Release}");
            return 0;
        }

        var db = OsInfoDb.LoadInstalled();
        if (db is null)
        {
            output.WriteLine("The operating-system database (osinfo-db) is not installed, so the system cannot be named.");
            return 0;
        }

        if (db.Identify(iso) is not { } match)
        {
            output.WriteLine(KnownDiscs.Identify(iso.VolumeId, file) is { } known
                ? $"System:    {known.Text}"
                : "No operating system in osinfo-db recognizes this disc.");
            return 0;
        }

        output.WriteLine(match.Ambiguous.Count == 0
            ? $"System:    {match.Os.Name}"
            : $"System:    {match.Os.Name} or {string.Join(" or ", match.Ambiguous.Select(a => a.Name))} (the disc label fits each)");
        var guest = GuestMapping.ToGuest(match.Os);
        output.WriteLine($"Profile:   {guest.Os}{(guest.Release.Length > 0 ? " " + guest.Release : "")}");
        return 0;
    }

    private static int Create(string[] args, QontrolPaths paths, Func<HostCapabilities> host, TextWriter output, TextWriter error)
    {
        var name = args[0];
        string? password = null;
        string? Option(string flag) => Array.IndexOf(args, flag) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        long? Number(string flag) => long.TryParse(Option(flag), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;
        if (args.Contains("--easy-install"))
        {
            if (!ReadPassword(Option, Console.In, error, out var read)) return 2;
            password = read;
        }

        if (Directory.Exists(System.IO.Path.Combine(NewMachineRoot(paths), name)))
        {
            error.WriteLine($"vmq create: {System.IO.Path.Combine(NewMachineRoot(paths), name)} already exists.");
            return 1;
        }

        var iso = Option("--iso") is { } f ? System.IO.Path.GetFullPath(f) : null;
        var guest = new GuestConfig { Os = Option("--os") ?? "linux" };
        if (iso is not null && Option("--os") is null)
        {
            if (IsoVolume.Read(iso) is not { } volume)
            {
                error.WriteLine($"vmq create: {iso} is not a disc image.");
                return 1;
            }

            if (OsInfoDb.LoadInstalled()?.Identify(volume) is { } match)
            {
                guest = GuestMapping.ToGuest(match.Os);
                output.WriteLine($"Detected {match.Os.Name}{(match.Ambiguous.Count > 0 ? $" (or {string.Join(", ", match.Ambiguous.Select(a => a.Name))}; pass --os to choose)" : "")}.");
            }
            else if (KnownDiscs.Identify(volume.VolumeId, iso) is { } known)
            {
                guest = known.Guest;
                output.WriteLine($"Detected {known.Text}");
            }
        }

        var disc = iso is not null ? WindowsMedia.Inspect(iso) : null;
        if (disc is { } windows && Option("--os") is null)
        {
            guest = new GuestConfig { Os = windows.Server ? "windows-server" : "windows", Release = windows.Release, OsInfoId = guest.OsInfoId };
            output.WriteLine($"The disc holds {windows.Description}.");
        }

        var isWindows = guest.Os is "windows" or "windows-server";
        WindowsInstallChoices? easy = null;
        LinuxInstallChoices? linuxEasy = null;
        if (args.Contains("--easy-install") && !isWindows)
        {
            if (iso is null || Option("--user") is not { } linuxUser || password is not { Length: > 0 } linuxPassword)
            {
                error.WriteLine("vmq create: Linux Easy Install needs --iso, --user NAME and --password-file FILE (the installers make no account without one).");
                return 2;
            }

            if (LinuxEasyInstall.Detect(iso) == LinuxInstaller.None)
            {
                error.WriteLine("vmq create: Easy Install does not know this disc's installer (it knows Ubuntu, the Fedora/RHEL family and Debian).");
                return 2;
            }

            linuxEasy = new LinuxInstallChoices
            {
                UserName = linuxUser,
                Password = linuxPassword,
                HostName = LinuxEasyInstall.HostName(name),
                TimeZone = TimeZoneInfo.Local.Id.Contains('/') ? TimeZoneInfo.Local.Id : "UTC",
                PowerOffWhenDone = args.Contains("--power-off-when-done"),
            };
        }
        else if (args.Contains("--easy-install"))
        {
            if (Option("--user") is not { } user)
            {
                error.WriteLine("vmq create: --easy-install needs --user NAME.");
                return 2;
            }

            if (!GuestHardware.Devices(guest).EasyInstall)
            {
                error.WriteLine("vmq create: Easy Install answers Windows 7 and newer; this Windows is older. Leave --easy-install out and answer its Setup yourself.");
                return 2;
            }

            // The edition asked for, else the one the disc was made for (a "Windows 7 Ultimate" disc also holds the Home editions).
            var index = (int)(Number("--edition") ?? disc?.DefaultEdition?.Index ?? 1);
            var edition = disc?.Editions.FirstOrDefault(e => e.Index == index);
            if (edition is not null && Number("--edition") is null && disc!.Editions.Count > 1) output.WriteLine($"Installing {edition.DisplayName} (edition {index}); --edition chooses another.");
            easy = new WindowsInstallChoices
            {
                UserName = user,
                Password = password ?? "",
                ComputerName = WindowsAnswerFile.ComputerName(name),
                EditionIndex = index,
                EditionName = edition?.Name ?? "",
                EditionDisplayName = edition?.DisplayName ?? "",
                // Windows older than 10 has no published setup keys: the disc's own default key for the edition installs it.
                DiscKey = GuestHardware.Devices(guest).InboxDevicesOnly ? disc?.DiscKeyFor(edition?.EditionId ?? "") ?? "" : "",
                Architecture = disc?.Architecture is { Length: > 0 } a ? a : "amd64",
                ConsumerDisc = disc?.ConsumerDisc != false,
                ProductKey = Option("--key") ?? "",
                FirstLogonCommands = Option("--first-logon") is { } cmd ? [cmd] : [],
                Lean = args.Contains("--lean"),
            };
        }

        if (easy is not null && GuestHardware.WindowsVersion(guest) is { Major: 6, Minor: < 2 } && easy.FirstLogonCommands.Any(c => c.Length > InstallSignal.Windows7CommandLimit))
        {
            error.WriteLine($"vmq create: Windows 7 runs a --first-logon command only when it is at most {InstallSignal.Windows7CommandLimit} characters long.");
            return 2;
        }

        if (easy is not null && !WindowsAnswerFile.HasKey(easy))
        {
            error.WriteLine($"vmq create: {(easy.EditionName.Length > 0 ? easy.EditionName : "This edition")} has no published setup key; pass --key YOUR-KEY or choose a Pro edition with --edition.");
            return 2;
        }

        var advice = GuestHardware.Firmware(guest, host(), null, disc?.Architecture);
        var uefi = args.Contains("--uefi") || (!args.Contains("--bios") && advice.Kind == FirmwareKind.Uefi);
        if (advice.ProblemWith(uefi ? FirmwareKind.Uefi : FirmwareKind.Bios) is { } problem) output.WriteLine($"Note: {problem}");
        var (_, dir) = MachineFactory.Create(new NewMachineRequest
        {
            Name = name,
            LibraryRoot = NewMachineRoot(paths),
            Guest = guest,
            InstallerIso = iso,
            DriversIso = Option("--drivers") is { } drv ? System.IO.Path.GetFullPath(drv) : null,
            MemoryMiB = Number("--memory-mib"),
            Cores = (int?)Number("--cores"),
            Firmware = uefi ? FirmwareKind.Uefi : FirmwareKind.Bios,
            Tpm = args.Contains("--tpm") || (isWindows && guest.Release == "11"),
            SecureBoot = uefi && !args.Contains("--no-secure-boot") && (args.Contains("--secure-boot") || Recommendations.SecureBoot(guest, host())),
            DiskGiB = Number("--disk-gib") ?? (isWindows ? 64 : guest.Os == "macos" ? 128 : GuestHardware.IsBazzite(guest) ? 120 : 32),
            WindowsEasyInstall = easy,
            LinuxEasyInstall = linuxEasy,
        });
        output.WriteLine($"Created {name} in {dir}.");
        return 0;
    }

    /// <summary>vmq share: a folder of this computer the machine sees (vmrun addSharedFolder); applies at the next power on.</summary>
    private static int Share(string target, string folder, bool readOnly, string? name, QontrolPaths paths, TextWriter output, TextWriter error)
    {
        if (Resolve(target, paths) is not { Machine: { } m } entry || entry.Kind != MachineKind.Native)
        {
            error.WriteLine($"vmq share: no VM Qontrol machine called '{target}'.");
            return 1;
        }

        var path = Path.GetFullPath(folder);
        if (!Directory.Exists(path))
        {
            error.WriteLine($"vmq share: {path} is not a folder.");
            return 1;
        }

        var tag = SharedFolders.SafeTag(name ?? Path.GetFileName(path.TrimEnd('/')));
        if (m.Shares.Any(x => SharedFolders.SafeTag(x.Tag) == tag || x.Path == path))
        {
            error.WriteLine($"vmq share: {m.Name} already shares a folder named '{tag}' or {path} itself; --name gives another name.");
            return 1;
        }

        var share = new ShareConfig { Path = path, Tag = tag, ReadOnly = readOnly };
        SettingsHistory.Save(m, m with { Shares = [.. m.Shares, share] }, entry.Path, entry.Directory);
        output.WriteLine($"{m.Name} shares {path}{(readOnly ? " (read only)" : "")} from its next power on: {SharedFolders.LinuxMount(share)} in Linux, "
                         + $"a drive named \u201c{SharedFolders.DisplayName(share)}\u201d in Windows (set up by itself once the guest tools answer).");
        return 0;
    }

    private static int Unshare(string target, string which, QontrolPaths paths, TextWriter output, TextWriter error)
    {
        if (Resolve(target, paths) is not { Machine: { } m } entry || entry.Kind != MachineKind.Native)
        {
            error.WriteLine($"vmq unshare: no VM Qontrol machine called '{target}'.");
            return 1;
        }

        var full = Directory.Exists(which) ? Path.GetFullPath(which) : null;
        var kept = m.Shares.Where(x => x.Path != full && SharedFolders.SafeTag(x.Tag) != SharedFolders.SafeTag(which)).ToList();
        if (kept.Count == m.Shares.Count)
        {
            error.WriteLine($"vmq unshare: {m.Name} shares no folder '{which}'. It shares: {(m.Shares.Count == 0 ? "nothing" : string.Join(", ", m.Shares.Select(x => $"{SharedFolders.SafeTag(x.Tag)} ({x.Path})")))}.");
            return 1;
        }

        SettingsHistory.Save(m, m with { Shares = kept }, entry.Path, entry.Directory);
        output.WriteLine($"{m.Name} stops sharing '{which}' at its next power on.");
        return 0;
    }

    private static int Template(string target, bool template, QontrolPaths paths, TextWriter output, TextWriter error)
    {
        var entry = Resolve(target, paths);
        if (entry?.Machine is not { } m)
        {
            error.WriteLine($"vmq template: no machine called '{target}'.");
            return 1;
        }

        if (MachineRunner.Find(m, paths) is not null)
        {
            error.WriteLine($"vmq template: power {m.Name} off first.");
            return 1;
        }

        try
        {
            MachineLifecycle.SetTemplate(m, entry.Directory, template);
        }
        catch (InvalidOperationException ex)
        {
            error.WriteLine($"vmq template: {ex.Message}");
            return 1;
        }

        output.WriteLine(template ? $"{m.Name} is a template: 'vmq clone {target} NEW --linked' makes machines from it." : $"{m.Name} is a machine again.");
        return 0;
    }

    private static int DiscardSuspended(string target, QontrolPaths paths, TextWriter output, TextWriter error)
    {
        var entry = Resolve(target, paths);
        if (entry?.Machine is not { } m)
        {
            error.WriteLine($"vmq discard-suspended: no machine called '{target}'.");
            return 1;
        }

        if (!MachineSuspend.IsSuspended(entry.Directory))
        {
            output.WriteLine($"{m.Name} is not suspended.");
            return 0;
        }

        MachineSuspend.Discard(entry.Directory);
        output.WriteLine($"{m.Name}'s saved state is gone; it will start afresh.");
        return 0;
    }

    private static int Clone(string target, string name, bool linked, QontrolPaths paths, TextWriter output, TextWriter error)
    {
        var entry = Resolve(target, paths);
        if (entry?.Machine is not { } m)
        {
            error.WriteLine($"vmq clone: no machine called '{target}'.");
            return 1;
        }

        if (MachineRunner.Find(m, paths) is not null)
        {
            error.WriteLine($"vmq clone: power {m.Name} off first; its disks must not change while they are cloned.");
            return 1;
        }

        var progress = new Progress<string>(output.WriteLine);
        var dir = linked
            ? MachineLifecycle.LinkedCloneAsync(m, entry.Directory, NewMachineRoot(paths), name, progress).GetAwaiter().GetResult().Directory
            : MachineLifecycle.CloneAsync(m, entry.Directory, NewMachineRoot(paths), name, progress).GetAwaiter().GetResult().Directory;
        output.WriteLine($"Created {name} in {dir}{(linked ? $", sharing {m.Name}'s disks as they were" : "")}.");
        return 0;
    }

    private static int Start(string target, bool headless, bool paused, QontrolPaths paths, Func<HostCapabilities> host, TextWriter output, TextWriter error)
    {
        var entry = Resolve(target, paths);
        if (entry?.Machine is not { } m)
        {
            error.WriteLine($"vmq start: no machine called '{target}'.");
            return 1;
        }

        var running = MachineRunner.StartAsync(m, entry.Directory, paths, host(), new StartOptions { Headless = headless, Paused = paused }).GetAwaiter().GetResult();
        output.WriteLine($"{m.Name} is running (process {running.Pid}){(running.SshPort is { } p ? $"; SSH: {m.Guest.SshCommand(p)}" : "")}.");
        if (!running.BootAssist.IsCompleted)
        {
            output.WriteLine("Starting the installer (pressing a key for the disc's boot prompt)…");
            running.BootAssist.GetAwaiter().GetResult();
        }
        if (!headless && m.Display.Backend == DisplayBackend.Spice)
        {
            var viewer = ViewerLauncher.Open(m, running, paths);
            output.WriteLine(viewer is null ? "No SPICE viewer is installed (spicy or remote-viewer); install one to see the screen." : $"Opened {viewer}.");
        }

        return 0;
    }

    private static int Control(string target, QontrolPaths paths, TextWriter output, TextWriter error, Func<RunningMachine, Task> action, int notRunning = 1)
    {
        var entry = Resolve(target, paths);
        if (entry?.Machine is not { } m)
        {
            error.WriteLine($"vmq: no machine called '{target}'.");
            return 1;
        }

        if (MachineRunner.Find(m, paths) is not { } running)
        {
            (notRunning == 0 ? output : error).WriteLine($"{m.Name}: {(MachineSuspend.IsSuspended(entry.Directory) ? "suspended" : "off")}");
            return notRunning;
        }

        action(running).GetAwaiter().GetResult();
        return 0;
    }

    private static LibraryEntry? Resolve(string target, QontrolPaths paths)
    {
        if (File.Exists(target) && target.EndsWith(".conf", StringComparison.Ordinal))
        {
            var import = QuickemuImporter.Import(target);
            return new LibraryEntry(MachineKind.Quickemu, System.IO.Path.GetFullPath(target), import.MachineDirectory, import.Machine, import.Notes, null);
        }

        var json = Directory.Exists(target) ? System.IO.Path.Combine(target, MachineStore.FileName) : target;
        if (File.Exists(json) && System.IO.Path.GetFileName(json) == MachineStore.FileName)
            return new LibraryEntry(MachineKind.Native, System.IO.Path.GetFullPath(json), System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(json))!, MachineStore.Load(json), [], null);
        return AppSettings.Load(paths).LibraryRoots.SelectMany(r => LibraryScanner.Scan(r, paths.State))
            .FirstOrDefault(e => string.Equals(e.Machine?.Name, target, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Where the app puts new machines: the first library folder in Preferences.</summary>
    private static string NewMachineRoot(QontrolPaths paths) => AppSettings.Load(paths).LibraryRoots[0];

    /// <summary>
    /// The Easy Install password: from --password-file (a file, or standard input with "-"; one trailing line break is
    /// dropped), else --password, which stays for scripts but is readable by anyone in the process list while vmq runs.
    /// </summary>
    private static int CreateFromCloud(string[] args, QontrolPaths paths, TextWriter output, TextWriter error)
    {
        var name = args[0];
        string? Option(string flag) => Array.IndexOf(args, flag) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        long? Number(string flag) => long.TryParse(Option(flag), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;
        if (Core.Downloads.CloudImages.All.FirstOrDefault(i => i.Id == Option("--cloud")) is not { } image)
        {
            error.WriteLine($"vmq create: no cloud image '{Option("--cloud")}'. 'vmq cloud-images' lists them.");
            return 2;
        }

        if (!ReadPassword(Option, Console.In, error, out var password)) return 2;
        IReadOnlyList<string> keys;
        try
        {
            keys = Option("--ssh-key") is { } keyFile ? [File.ReadAllText(keyFile).Trim()] : Core.Downloads.CloudImages.LocalPublicKeys();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"vmq create: the key could not be read ({ex.Message}).");
            return 1;
        }

        if (keys.Count == 0 && string.IsNullOrEmpty(password))
        {
            error.WriteLine("vmq create: give --password-file or --ssh-key (no public key was found in ~/.ssh), or nobody could sign in.");
            return 2;
        }

        var choices = new Core.Downloads.CloudChoices
        {
            Name = name,
            UserName = Option("--user") ?? Environment.UserName,
            Password = password ?? "",
            SshKeys = keys,
            DiskGiB = Number("--disk-gib") ?? 20,
            MemoryMiB = Number("--memory-mib") ?? 2048,
            Cores = (int)(Number("--cores") ?? 2),
        };
        var progress = new Progress<Core.Downloads.DownloadProgress>(p =>
        {
            if (p.ExpectedBytes is > 0 and var total) output.Write($"\r{p.Status} {100 * p.Bytes / total}%   ");
            else output.Write($"\r{p.Status}   ");
        });
        try
        {
            var resolved = Core.Downloads.CloudImages.ResolveAsync(image).GetAwaiter().GetResult();
            var file = Core.Downloads.CloudImages.GetAsync(paths, resolved, progress).GetAwaiter().GetResult();
            var (m, dir) = Core.Downloads.CloudImages.CreateAsync(NewMachineRoot(paths), image, file, choices).GetAwaiter().GetResult();
            output.WriteLine();
            output.WriteLine($"Created {m.Name} from {resolved.FileName} in {dir}.");
            output.WriteLine($"Account {m.Guest.Account}{(keys.Count > 0 ? $" with {keys.Count} SSH key(s)" : "")}{(string.IsNullOrEmpty(password) ? "" : " and a password")}. 'vmq start {Quote(m.Name)}' then 'vmq status' gives the SSH command.");
            return 0;
        }
        catch (Core.Downloads.DownloadFailedException ex)
        {
            output.WriteLine();
            error.WriteLine($"vmq create: {ex.Message}");
            return 1;
        }
    }

    internal static bool ReadPassword(Func<string, string?> option, TextReader stdin, TextWriter error, out string? password)
    {
        password = option("--password");
        if (option("--password-file") is not { } source) return true;
        if (password is not null)
        {
            error.WriteLine("vmq create: give --password or --password-file, not both.");
            return false;
        }

        try
        {
            var text = source == "-" ? stdin.ReadToEnd() : File.ReadAllText(source);
            password = text.EndsWith("\r\n", StringComparison.Ordinal) ? text[..^2] : text.EndsWith('\n') ? text[..^1] : text;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"vmq create: the password file could not be read ({ex.Message}).");
            return false;
        }
    }

    private static string Quote(string s) => s.Any(c => c is ' ' or '(' or ')' or '\'' or '"' or '$') ? $"'{s.Replace("'", "'\\''", StringComparison.Ordinal)}'" : s;

    /// <summary>The host check, as the welcome page shows it: one line per check, the install command under what is missing. Exit 1 when something is missing.</summary>
    private static int Doctor(QontrolPaths paths, HostCapabilities host, TextWriter output)
    {
        var distro = Core.Hosts.Doctor.DetectThisDistro();
        var checks = Core.Hosts.Doctor.Run(host, distro, AppSettings.Load(paths).LibraryRoots[0]);
        foreach (var c in checks.OrderByDescending(c => c.Status))
        {
            var badge = c.Status switch { CheckStatus.Ok => "ok       ", CheckStatus.Optional => "optional ", CheckStatus.Warning => "attention", _ => "MISSING  " };
            output.WriteLine($"{badge}  {c.Title}: {c.Detail}");
            if (c.Fix is { } fix && c.Status != CheckStatus.Ok) output.WriteLine($"           {fix}");
        }

        var missing = checks.Count(c => c.Status == CheckStatus.Missing);
        var system = Core.Hosts.Doctor.ThisSystemName() ?? distro.ToString();
        output.WriteLine(missing == 0 ? $"Ready ({system})." : $"{missing} missing ({system}).");
        return missing == 0 ? 0 : 1;
    }

    private static int Import(string[] args, QontrolPaths paths, TextWriter output, TextWriter error)
    {
        paths.EnsureCreated();
        var file = Path.GetFullPath(args[1]);
        var root = AppSettings.Load(paths).LibraryRoots[0];
        Directory.CreateDirectory(root);
        try
        {
            if (file.EndsWith(".tar", StringComparison.OrdinalIgnoreCase))
            {
                var dir = MachineExport.UnpackAsync(file, root, CancellationToken.None).GetAwaiter().GetResult();
                output.WriteLine($"Brought in {Path.GetFileName(dir)} in {dir} (every file checked against its manifest).");
                return 0;
            }

            var f = Core.Import.MachineImporter.Read(file, root);
            if (Array.IndexOf(args, "--name") is var n and >= 0 && n + 1 < args.Length) f = f with { Name = args[n + 1] };
            foreach (var note in f.Notes) output.WriteLine($"note: {note}");
            if (f.Problems.Count > 0)
            {
                foreach (var p in f.Problems) error.WriteLine(p);
                return 1;
            }

            var last = -1;
            var progress = new SyncProgress(p =>
            {
                var step = (int)p.Percent / 10;
                if (step == last) return;
                last = step;
                output.WriteLine($"{p.Status} {p.Percent:0}%");
            });
            var (m, folder) = Core.Import.MachineImporter.ImportAsync(f, root, progress, CancellationToken.None).GetAwaiter().GetResult();
            output.WriteLine($"Imported {m.Name} from {f.Kind} in {folder}.");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or System.Xml.XmlException)
        {
            error.WriteLine($"{Path.GetFileName(file)} was not imported: {ex.Message}");
            return 1;
        }
    }

    private sealed class SyncProgress(Action<Core.Import.ImportProgress> report) : IProgress<Core.Import.ImportProgress>
    {
        public void Report(Core.Import.ImportProgress value) => report(value);
    }

    /// <summary>Copies one file between this computer and the guest through the guest agent.</summary>
    private static int CopyGuest(string machine, string local, string guest, bool toGuest, QontrolPaths paths, TextWriter output, TextWriter error)
    {
        var failed = false;
        var rc = Control(machine, paths, output, error, async r =>
        {
            var agent = new GuestAgentClient(r.Paths.Agent);
            long? bytes;
            if (toGuest)
            {
                await using var source = File.OpenRead(local);
                bytes = await agent.WriteFileAsync(guest, source).ConfigureAwait(false);
            }
            else
            {
                var partial = local + ".part";
                await using (var target = File.Create(partial)) bytes = await agent.ReadFileAsync(guest, target).ConfigureAwait(false);
                if (bytes is null) File.Delete(partial);
                else File.Move(partial, local, overwrite: true);
            }

            if (bytes is null)
            {
                error.WriteLine($"vmq copy: {agent.LastError ?? "the guest agent refused"}");
                failed = true;
                return;
            }

            output.WriteLine(toGuest ? $"Copied {bytes:N0} bytes to {r.Name}: {guest}" : $"Copied {bytes:N0} bytes from {r.Name} to {Path.GetFullPath(local)}");
        });
        return rc != 0 ? rc : failed ? 1 : 0;
    }
}
