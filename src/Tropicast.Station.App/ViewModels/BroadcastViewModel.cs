using System.ComponentModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tropicast.Station.Encoding;

namespace Tropicast.Station.App.ViewModels;

public sealed partial class BroadcastViewModel : ViewModelBase, IDisposable
{
    private readonly BroadcastController _controller;
    private readonly IBroadcastConfirmation _confirmation;
    private readonly ProfileEditorViewModel _profiles;
    private readonly AudioDevicesViewModel _audio;
    private readonly AccountViewModel _account;
    private readonly GeneralSettingsViewModel _settings;
    private bool _disposed;
    private bool _confirming;

    public BroadcastViewModel(BroadcastController controller, IBroadcastConfirmation confirmation,
        ProfileEditorViewModel profiles, AudioDevicesViewModel audio, AccountViewModel account, GeneralSettingsViewModel settings)
    {
        _settings = settings;
        _controller = controller;
        _confirmation = confirmation;
        _profiles = profiles;
        _audio = audio;
        _account = account;
        controller.Changed += OnChanged;
        profiles.PropertyChanged += OnSelectionChanged;
        audio.PropertyChanged += OnSelectionChanged;
        account.PropertyChanged += OnSelectionChanged;
    }

    /// <summary>Broadcast to a station of the Tropicast account (default once signed in), or to a manual profile.</summary>
    [ObservableProperty] public partial bool UseStation { get; set; }
    public bool UseProfile
    {
        get => !UseStation;
        set => UseStation = !value;
    }

    [ObservableProperty] public partial BroadcastState State { get; set; } = BroadcastState.Idle;
    [ObservableProperty] public partial string Status { get; set; } = "Select a saved profile and audio source, then Go Live.";
    [ObservableProperty] public partial string Elapsed { get; set; } = "00:00:00";
    [ObservableProperty] public partial bool IsActive { get; set; }
    /// <summary>The consent screen waits for an answer: Go Live is off, from the window and the tray.</summary>
    [ObservableProperty] public partial bool IsConsentPending { get; set; }
    [ObservableProperty] public partial bool IsReconnecting { get; set; }
    [ObservableProperty] public partial string ReconnectStatus { get; set; } = "";
    [ObservableProperty] public partial string Diagnostics { get; set; } = "Reconnects: 0; downtime: 00:00:00";
    /// <summary>One line per published stream while more than one is configured, e.g. "MP3 /x/live.mp3: Live".</summary>
    [ObservableProperty] public partial string OutputStatus { get; set; } = "";
    public bool HasOutputStatus => OutputStatus.Length > 0;
    /// <summary>The recording is being written: the Go Live bar and the tray show it.</summary>
    [ObservableProperty] public partial bool IsRecording { get; set; }
    /// <summary>Time and size of the recording, e.g. "REC 00:12:34 · 11.8 MB".</summary>
    [ObservableProperty] public partial string RecordingLabel { get; set; } = "";
    /// <summary>The recording stopped or could not start; the broadcast goes on.</summary>
    [ObservableProperty] public partial bool HasRecordingWarning { get; set; }
    /// <summary>What happened to this broadcast's recording; empty when none was asked for.</summary>
    [ObservableProperty] public partial string RecordingStatus { get; set; } = "";
    public bool HasRecordingStatus => RecordingStatus.Length > 0;
    public IRelayCommand OpenRecordingsFolderCommand => _settings.OpenRecordingsFolderCommand;
    public string StateLabel => State.ToString();
    public string ActionLabel => IsActive ? "Stop broadcast" : "Go Live";
    public string TrayLabel => $"Tropicast Station — {StateLabel} ({Elapsed}){(IsRecording ? " — recording" : "")}"
        + (IsReconnecting ? $" — {ReconnectStatus}" : "");
    public bool HasActiveBroadcast => _controller.Snapshot.IsActive;
    public string StreamSettings => UseStation
        ? _account.SelectedStation is { } station
            ? $"Station {station.Name}: MP3, plus Opus when the plan includes it, at bitrates within the plan. Tropicast provides the address and password."
            : "Sign in and select a station to see its stream settings."
        : _profiles.SelectedProfile is { } profile
        ? $"{profile.BitrateKbps} kbps {(profile.ContentType == "audio/ogg" ? "Opus" : "MP3")}, {profile.SampleRate} Hz, {(profile.Channels == 1 ? "mono" : "stereo")}"
            + (profile.PublishOpus ? $", plus {profile.OpusBitrateKbps} kbps Opus on {profile.OpusMount}" : "")
            + $". Stream name: {(profile.StreamName.Length == 0 ? "(not set)" : profile.StreamName)}"
        : "Select a saved profile to see its stream settings.";
    /// <summary>The station or profile Go Live publishes to.</summary>
    private Guid? TargetId => UseStation ? _account.SelectedStation?.StationId : _profiles.SelectedProfile?.Id;
    private bool CanGoLive => !IsActive && !IsConsentPending && !_disposed && !_confirming && !_profiles.IsBusy && !_audio.IsBusy && !_account.IsBusy
        && !_account.IsSigningIn && TargetId is not null && (_audio.SelectedInput ?? _audio.SelectedOutput) is not null;
    private bool CanStop => IsActive && State != BroadcastState.Stopping && !_confirming && !_disposed;
    private bool CanRetryNow => !_disposed && !_confirming && _controller.Snapshot.State == BroadcastState.Reconnecting
        && !_controller.Snapshot.IsRetryConnecting;

    [RelayCommand(CanExecute = nameof(CanRetryNow))]
    private async Task RetryNowAsync()
    {
        await _controller.RetryNowAsync();
        ApplySnapshot();
    }

    [RelayCommand(CanExecute = nameof(CanGoLive))]
    private async Task GoLiveAsync()
    {
        var target = TargetId!.Value;
        var device = (_audio.SelectedInput ?? _audio.SelectedOutput)!;
        SetLocked(true);
        await _controller.StartAsync(target, device.Id,
            recordingFolder: _settings.RecordBroadcast ? _settings.RecordingsFolder : null);
        ApplySnapshot();
    }

    [RelayCommand(CanExecute = nameof(CanStop))]
    private async Task StopAsync()
    {
        if (await ConfirmAsync(false))
        {
            await _controller.StopAsync();
            ApplySnapshot();
        }
    }

    public async Task<bool> RequestCloseAsync()
    {
        if (!_controller.Snapshot.IsActive)
        {
            return true;
        }
        if (!await ConfirmAsync(true))
        {
            return false;
        }
        await _controller.StopAsync();
        ApplySnapshot();
        return !_controller.Snapshot.IsActive;
    }

    private async Task<bool> ConfirmAsync(bool closing)
    {
        if (_confirming)
        {
            return false;
        }
        _confirming = true;
        NotifyCommands();
        try
        {
            if (_controller.Snapshot.State == BroadcastState.Connecting)
            {
                // No audio has gone live yet; cancellation does not need a live-stream warning.
                return true;
            }
            return await _confirmation.ConfirmStopAsync(closing);
        }
        finally
        {
            _confirming = false;
            NotifyCommands();
        }
    }

    private void SetLocked(bool locked)
    {
        _profiles.IsBroadcastLocked = locked;
        _audio.IsBroadcastLocked = locked;
        _account.IsBroadcastLocked = locked;
    }

    private void OnChanged(object? sender, BroadcastChangedEventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            ApplySnapshot();
        }
        else
        {
            Dispatcher.UIThread.Post(ApplySnapshot);
        }
    }

    private void ApplySnapshot()
    {
        if (_disposed)
        {
            return;
        }
        var snapshot = _controller.Snapshot;
        State = snapshot.State;
        IsActive = snapshot.IsActive;
        IsReconnecting = snapshot.State == BroadcastState.Reconnecting;
        ReconnectStatus = snapshot.IsRetryConnecting ? $"Attempt {snapshot.RetryAttempt}: connecting / waiting for audio."
            : $"Attempt {snapshot.RetryAttempt} in {Math.Ceiling(snapshot.RetryIn.TotalSeconds):0} seconds.";
        Diagnostics = $"Reconnects: {snapshot.ReconnectCount}; downtime: {(int)snapshot.Downtime.TotalHours:00}:{snapshot.Downtime.Minutes:00}:{snapshot.Downtime.Seconds:00}";
        Status = snapshot.Message;
        OutputStatus = snapshot.Outputs is { Count: > 1 } outputs && snapshot.IsActive
            ? string.Join(Environment.NewLine, outputs.Select(o => $"{o.Codec} {o.Mount}: {o.State} — {o.Message}"))
            : "";
        OnPropertyChanged(nameof(HasOutputStatus));
        ApplyRecording(snapshot.Recording);
        Elapsed = $"{(int)snapshot.Elapsed.TotalHours:00}:{snapshot.Elapsed.Minutes:00}:{snapshot.Elapsed.Seconds:00}";
        SetLocked(IsActive);
        OnPropertyChanged(nameof(StateLabel));
        OnPropertyChanged(nameof(ActionLabel));
        OnPropertyChanged(nameof(TrayLabel));
        NotifyCommands();
    }

    private void ApplyRecording(RecordingSnapshot? recording)
    {
        IsRecording = recording?.State == RecordingState.Recording;
        HasRecordingWarning = recording?.State == RecordingState.Failed;
        RecordingLabel = recording is { State: RecordingState.Recording } r
            ? $"REC {(int)r.Elapsed.TotalHours:00}:{r.Elapsed.Minutes:00}:{r.Elapsed.Seconds:00} · {Megabytes(r.Bytes)}"
            : HasRecordingWarning ? "Recording stopped" : "";
        RecordingStatus = recording?.Message ?? "";
        OnPropertyChanged(nameof(HasRecordingStatus));
    }

    private static string Megabytes(long bytes)
        => string.Create(CultureInfo.CurrentCulture, $"{bytes / 1_000_000.0:0.0} MB");

    private void OnSelectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        NotifyCommands();
        if (sender == _account && e.PropertyName == nameof(AccountViewModel.IsSignedIn) && !IsActive)
        {
            UseStation = _account.IsSignedIn;
        }
        if (e.PropertyName is nameof(ProfileEditorViewModel.SelectedProfile) or nameof(AccountViewModel.SelectedStation))
        {
            OnPropertyChanged(nameof(StreamSettings));
        }
    }

    partial void OnIsConsentPendingChanged(bool value) => NotifyCommands();

    partial void OnUseStationChanged(bool value)
    {
        OnPropertyChanged(nameof(UseProfile));
        OnPropertyChanged(nameof(StreamSettings));
        NotifyCommands();
    }
    private void NotifyCommands()
    {
        GoLiveCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        RetryNowCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        _disposed = true;
        _controller.Changed -= OnChanged;
        _profiles.PropertyChanged -= OnSelectionChanged;
        _audio.PropertyChanged -= OnSelectionChanged;
        _account.PropertyChanged -= OnSelectionChanged;
        GC.SuppressFinalize(this);
    }
}
