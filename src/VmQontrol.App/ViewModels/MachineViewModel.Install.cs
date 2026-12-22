using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VmQontrol.Core;
using VmQontrol.Core.Install;
using VmQontrol.Core.Machines;
using VmQontrol.Core.Runtime;

namespace VmQontrol.App.ViewModels;

/// <summary>The "Installing for you" card: what Easy Install is doing, from power on to the guest's own "finished".</summary>
public sealed partial class MachineViewModel
{
    [ObservableProperty]
    private InstallProgress _install = new(InstallStage.None);

    private bool IsWindowsGuest => Machine.Guest.Os is "windows" or "windows-server";

    private string InstallSystem => Machine.EasyInstall?.System is { Length: > 0 } s ? s : GuestLabel;

    public bool ShowInstallCard => Install.Stage is InstallStage.NotStarted or InstallStage.Installing
                                   || (Install.Stage == InstallStage.Finished && !Install.Acknowledged)
                                   || ShowEasyInstallOffer;

    /// <summary>The disk is empty, an installer disc is in, and nothing answers it: offer Easy Install (MachineFactory.CanAddEasyInstall).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEasyInstallOffer))]
    private bool _canAddEasyInstall;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEasyInstallOffer))]
    private bool _easyInstallOfferDismissed;

    public bool ShowEasyInstallOffer => CanAddEasyInstall && !EasyInstallOfferDismissed && Install.Stage == InstallStage.None && IsOff;

    partial void OnCanAddEasyInstallChanged(bool value) => NotifyInstall();

    partial void OnEasyInstallOfferDismissedChanged(bool value) => NotifyInstall();

    [RelayCommand]
    private void SetUpEasyInstall() => _shell.SetUpEasyInstall(this);

    [RelayCommand]
    private void DismissEasyInstallOffer() => EasyInstallOfferDismissed = true;

    /// <summary>The installation has not finished and can be started again with different answers (MachineFactory.CanRestartEasyInstall).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowChangeAnswers))]
    private bool _canChangeAnswers;

    /// <summary>"Change answers…" on the install card: for a wrong product key, edition, name or password noticed after the start.</summary>
    public bool ShowChangeAnswers => CanChangeAnswers && !IsSuspended && Install.Stage is InstallStage.NotStarted or InstallStage.Installing;

    [RelayCommand]
    private void ChangeAnswers() => _shell.ChangeEasyInstallAnswers(this);

    /// <summary>
    /// "It has finished" on the install card, once the install has been going for a while: the card hears "installed"
    /// from the guest itself, and a guest that never says it must not leave the card wrong for good.
    /// </summary>
    public bool ShowMarkInstalled => Install.Stage == InstallStage.Installing && Install.Started is { } started && DateTimeOffset.Now - started > TimeSpan.FromMinutes(5);

    [RelayCommand]
    private async Task MarkInstalledAsync()
    {
        var dir = Entry.Directory;
        try
        {
            await Task.Run(() => InstallSignal.MarkFinished(dir, DateTimeOffset.Now)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"{Name}: could not note the install as finished ({ex.Message}).");
        }

        await RefreshInstallAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Turns the machine off at once and waits until its page knows it is off; <c>true</c> when it is. For starting an
    /// installation over: Setup has nothing to save, and the disk it wrote is erased next.
    /// </summary>
    internal async Task<bool> PowerOffAndWaitAsync()
    {
        var watcher = await Ui.InvokeAsync(() => _watcher).ConfigureAwait(false);
        if (watcher?.Machine is { } running)
        {
            try
            {
                await Task.Run(() => MachineRunner.PowerOffAsync(running, CancellationToken.None)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is QmpException or IOException or System.Net.Sockets.SocketException)
            {
                Log.Warn($"{Name}: power off before starting the installation over failed ({ex.Message}).");
            }

            if (await Task.WhenAny(watcher.Exited, Task.Delay(TimeSpan.FromSeconds(20))).ConfigureAwait(false) != watcher.Exited) return false;
        }

        // The page hears of the exit on the UI thread; Power on is allowed again only after that.
        for (var i = 0; i < 100; i++)
        {
            if (await Ui.InvokeAsync(() => IsOff).ConfigureAwait(false)) return true;
            await Task.Delay(100).ConfigureAwait(false);
        }

        return false;
    }

    public bool InstallWorking => Install.Stage == InstallStage.Installing && IsActive;

    public bool InstallWaiting => Install.Stage == InstallStage.Installing && !IsActive;

    public bool InstallFinished => Install.Stage == InstallStage.Finished;

    public bool InstallNotStarted => Install.Stage == InstallStage.NotStarted;

    public string InstallTitle => ShowEasyInstallOffer ? $"Let VM Qontrol install {GuestLabel} for you?" : Install.Stage switch
    {
        InstallStage.NotStarted => $"{InstallSystem} installs itself",
        InstallStage.Installing when IsActive => $"Installing {InstallSystem} for you",
        InstallStage.Installing => $"Installing {InstallSystem}: waiting for power",
        InstallStage.Finished => $"{InstallSystem} is installed",
        _ => "",
    };

    private string Account => Machine.EasyInstall?.UserName is { Length: > 0 } u ? u : "your account";

    private string EndsAt => IsWindowsGuest
        ? $"at the Windows desktop, signed in as {Account}"
        : $"at the sign-in screen, ready for {Machine.Guest.Account ?? Account} and the password you chose";

    public string InstallBody => ShowEasyInstallOffer
        ? "This machine's disk is still empty and its installer disc is in. Easy Install answers every installer question from a name and password you enter once; you come back to a finished system instead of clicking through Setup."
        : Install.Stage switch
    {
        InstallStage.NotStarted =>
            $"Power it on and VM Qontrol answers every question Setup asks. The machine restarts by itself a few times and ends {EndsAt}. There is nothing to press.",
        InstallStage.Installing when IsActive =>
            $"Nothing to press: VM Qontrol answered Setup's questions. The machine restarts by itself a few times and ends {EndsAt}. "
            + "Closing the viewer or this app does not stop it; this card says when it is done.",
        InstallStage.Installing =>
            "The machine was turned off part way through. Power it on and Setup carries on from where it was.",
        InstallStage.Finished => (Install.Took is { } took ? $"Installed for you in {Minutes(took)}. " : "Installed for you. ")
                                 + (IsWindowsGuest ? $"It signs in as {Account} by itself." : $"Sign in as {Machine.Guest.Account ?? Account} with the password you chose."),
        _ => "",
    };

    public string InstallTime => Install.Stage switch
    {
        InstallStage.Installing when Install.Started is { } s =>
            $"Started {Ago(DateTimeOffset.Now - s)} · usually takes {(IsWindowsGuest ? "20 to 30" : "10 to 25")} minutes",
        InstallStage.NotStarted or InstallStage.Installing => $"Usually takes {(IsWindowsGuest ? "20 to 30" : "10 to 25")} minutes",
        _ => "",
    };

    public bool HasInstallTime => InstallTime.Length > 0;

    public bool ShowLeanNote => Machine.EasyInstall?.Lean == true && Install.Stage != InstallStage.Finished;

    public string LeanNote => "Lean Windows is on: promotions, games and ads are left out while it installs.";

    private static string Minutes(TimeSpan t) => t.TotalMinutes < 1.5 ? "a minute" : $"{Math.Round(t.TotalMinutes)} minutes";

    private static string Ago(TimeSpan t) => t.TotalMinutes < 1 ? "just now" : t.TotalMinutes < 1.5 ? "a minute ago" : $"{Math.Round(t.TotalMinutes)} minutes ago";

    partial void OnInstallChanged(InstallProgress? oldValue, InstallProgress newValue)
    {
        if (oldValue?.Stage == InstallStage.Installing && newValue.Stage == InstallStage.Finished)
            _shell.Note($"{InstallSystem} finished installing on {Name}.");
        NotifyInstall();
    }

    // The card's words depend on whether the machine is on.
    partial void OnStateChanged(PowerState value) => NotifyInstall();

    private void NotifyInstall()
    {
        foreach (var name in new[]
                 {
                     nameof(ShowInstallCard), nameof(InstallWorking), nameof(InstallWaiting), nameof(InstallFinished), nameof(InstallNotStarted),
                     nameof(ShowEasyInstallOffer), nameof(InstallTitle), nameof(InstallBody), nameof(InstallTime), nameof(HasInstallTime), nameof(ShowLeanNote), nameof(LibraryLabel),
                     nameof(ShowChangeAnswers), nameof(ShowMarkInstalled),
                 })
            OnPropertyChanged(name);
    }

    /// <summary>Reads the signal file on a worker; texts that depend on the power state are re-announced either way.</summary>
    private async Task RefreshInstallAsync()
    {
        var machine = Machine;
        var dir = Entry.Directory;
        InstallProgress progress;
        bool offer;
        bool startOver;
        try
        {
            (progress, offer, startOver) = await Task.Run(() => (InstallSignal.Read(machine, dir), MachineFactory.CanAddEasyInstall(machine, dir), MachineFactory.CanRestartEasyInstall(machine, dir))).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"{Name}: could not read the install signal ({ex.Message}).");
            return;
        }

        Ui.Post(() =>
        {
            CanAddEasyInstall = offer;
            CanChangeAnswers = startOver;
            if (Install == progress) NotifyInstall();
            else Install = progress;
        });
    }

    /// <summary>While the machine runs and installs: a look every five seconds (the elapsed time moves too).</summary>
    private async Task InstallLoopAsync(MachineWatcher watcher)
    {
        if (Machine.EasyInstall is null) return;
        while (!watcher.Exited.IsCompleted)
        {
            await RefreshInstallAsync().ConfigureAwait(false);
            if (Install.Stage is InstallStage.Finished or InstallStage.None) return;
            await Task.WhenAny(watcher.Exited, Task.Delay(5000)).ConfigureAwait(false);
        }
    }

    [RelayCommand]
    private async Task AcknowledgeInstallAsync()
    {
        var dir = Entry.Directory;
        var finished = Install.Finished ?? DateTimeOffset.Now;
        try
        {
            await Task.Run(() => InstallSignal.Acknowledge(dir, finished)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"{Name}: could not note the install card as read ({ex.Message}).");
        }

        await RefreshInstallAsync().ConfigureAwait(false);
    }
}
