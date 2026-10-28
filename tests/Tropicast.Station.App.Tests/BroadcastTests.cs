using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Tropicast.Station.App.ViewModels;
using Tropicast.Station.App.Views;
using Tropicast.Station.Audio;
using Tropicast.Station.Core.Broadcasting;
using Tropicast.Station.Core.Profiles;
using Tropicast.Station.Encoding;
using Tropicast.Station.Infrastructure;
using Tropicast.Station.Tests;

namespace Tropicast.Station.App.Tests;

public sealed class BroadcastTests
{
    [AvaloniaFact]
    public async Task Three_step_flow_locks_settings_and_stop_requires_confirmation()
    {
        var profile = TestProfiles.Valid() with { BitrateKbps = 192, SampleRate = 44100, Channels = 2, StreamName = "Saved radio" };
        var encoder = new FakeEncoder();
        var confirmation = new Confirmation();
        using var host = CreateHost(profile, encoder, confirmation);
        var window = host.Services.GetRequiredService<MainWindow>();
        window.Show();
        var model = host.Services.GetRequiredService<MainViewModel>();
        using var tray = new BroadcastTray(window, model.Broadcast);
        await model.Profiles.LoadCommand.ExecuteAsync(null);
        await model.Audio.RefreshCommand.ExecuteAsync(null);
        var button = window.Find<Button>("GoLiveButton")!;
        Assert.False(model.Broadcast.GoLiveCommand.CanExecute(null));
        Assert.Equal("Go Live", AutomationProperties.GetName(button));
        model.Profiles.SelectedProfile = profile;
        Assert.False(model.Broadcast.GoLiveCommand.CanExecute(null));
        model.Audio.SelectedInput = model.Audio.Inputs[0];
        model.Audio.SampleRate = 48000;
        model.Audio.Channels = 1; // Preview settings must not override the selected saved profile.
        Assert.True(model.Broadcast.GoLiveCommand.CanExecute(null));
        Assert.True(button.Focusable);
        await model.Broadcast.GoLiveCommand.ExecuteAsync(null);
        await UntilAsync(() => model.Broadcast.State == BroadcastState.Live);
        await UntilAsync(() => model.Audio.Levels.ChannelLevels.Count == 2
            && model.Audio.Levels.ChannelLevels[0].Peak > -20);
        Assert.True(model.Audio.Levels.IsActive);
        Assert.Equal(192, encoder.Options?.BitrateKbps);
        Assert.Equal(44100, encoder.Options?.Format.SampleRate);
        Assert.Equal(2, encoder.Options?.Format.Channels);
        Assert.Contains("Saved radio", window.Find<TextBlock>("SavedStreamSettings")!.Text!, StringComparison.Ordinal);
        Assert.False(model.Profiles.CanManage);
        Assert.False(model.Profiles.TestCommand.CanExecute(null));
        Assert.False(model.Profiles.SaveCommand.CanExecute(null));
        Assert.False(model.Audio.CanChoose);
        Assert.False(model.Audio.StopCommand.CanExecute(null));
        Assert.False(window.Find<ComboBox>("BroadcastProfilePicker")!.IsEnabled);
        Assert.True(window.Find<Button>("StopBroadcastButton")!.IsVisible);
        Assert.Equal("Live", window.Find<TextBlock>("BroadcastState")!.Text);
        Assert.Contains("Live", Assert.Single(TrayIcon.GetIcons(Application.Current!)!).ToolTipText!, StringComparison.Ordinal);
        confirmation.Allow = false;
        await model.Broadcast.StopCommand.ExecuteAsync(null);
        Assert.Equal(BroadcastState.Live, model.Broadcast.State);
        Assert.Equal(0, encoder.Session.Disposals);
        confirmation.Allow = true;
        await model.Broadcast.StopCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(BroadcastState.Idle, model.Broadcast.State);
        model.Audio.Levels.Refresh();
        Assert.False(model.Audio.Levels.IsActive);
        Assert.True(model.Profiles.CanManage);
        Assert.True(model.Audio.CanChoose);
        Assert.Equal(1, encoder.Session.Disposals);
        Assert.Equal(2, confirmation.Requests);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Record_box_records_the_broadcast_is_remembered_and_locked_while_live()
    {
        var profile = TestProfiles.Valid() with { Name = "Radio Soa" };
        var recorder = new FakeRecorder();
        var folders = new FakeFolders();
        var folder = Path.Combine(Path.GetTempPath(), $"tc-app-recordings-{Guid.NewGuid():N}");
        using var host = CreateHost(profile, new FakeEncoder(), new Confirmation { Allow = true }, services =>
        {
            services.AddSingleton<IBroadcastRecorder>(recorder);
            services.AddSingleton<IFolderLauncher>(folders);
        });
        var window = host.Services.GetRequiredService<MainWindow>();
        window.Show();
        var model = host.Services.GetRequiredService<MainViewModel>();
        var store = host.Services.GetRequiredService<MemoryAppSettings>();
        using var tray = new BroadcastTray(window, model.Broadcast);
        await model.Settings.LoadCommand.ExecuteAsync(null);
        await model.Settings.ChooseRecordingsFolderAsync(folder);
        await model.Profiles.LoadCommand.ExecuteAsync(null);
        await model.Audio.RefreshCommand.ExecuteAsync(null);
        model.Profiles.SelectedProfile = profile;
        model.Audio.SelectedInput = model.Audio.Inputs[0];
        var box = window.Find<CheckBox>("RecordBroadcastBox")!;
        Assert.Equal("Record this broadcast", AutomationProperties.GetName(box));
        Assert.False(box.IsChecked);
        box.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.True(model.Settings.RecordBroadcast);
        Assert.True(store.Settings.RecordBroadcast);
        Assert.Equal(folder, store.Settings.RecordingsFolder);

        await model.Broadcast.GoLiveCommand.ExecuteAsync(null);
        await UntilAsync(() => model.Broadcast.IsRecording);
        var path = Assert.Single(recorder.Paths);
        Assert.Equal(folder, Path.GetDirectoryName(path));
        Assert.StartsWith("Radio Soa-", Path.GetFileName(path), StringComparison.Ordinal);
        Assert.False(box.IsEnabled);
        Assert.True(window.Find<Border>("RecordingIndicator")!.IsVisible);
        Assert.StartsWith("REC 00:00:", model.Broadcast.RecordingLabel, StringComparison.Ordinal);
        // The REC badge replaces the live time: one clock in the bar.
        Assert.False(window.Find<TextBlock>("ElapsedTime")!.IsVisible);
        Assert.Contains("recording", Assert.Single(TrayIcon.GetIcons(Application.Current!)!).ToolTipText!, StringComparison.Ordinal);
        Assert.Contains("REC", tray.Menu.Items.OfType<NativeMenuItem>().First().Header!, StringComparison.Ordinal);

        await model.Broadcast.StopCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, recorder.Session.Disposals);
        Assert.True(box.IsEnabled);
        Assert.False(window.Find<Border>("RecordingIndicator")!.IsVisible);
        Assert.Contains($"saved: {Path.GetFileName(path)}", model.Broadcast.RecordingStatus, StringComparison.Ordinal);
        Assert.True(window.Find<Button>("OpenRecordingsButton")!.IsEffectivelyVisible);
        tray.Item("Open recordings folder").Command!.Execute(null);
        Assert.Equal([folder], folders.Opened);

        // A recording failure is a warning; the broadcast stays live.
        recorder.StartError = new IOException("Recording could not start: the recordings folder is not writable.");
        await model.Broadcast.GoLiveCommand.ExecuteAsync(null);
        await UntilAsync(() => model.Broadcast.HasRecordingWarning);
        Assert.Equal(BroadcastState.Live, model.Broadcast.State);
        Assert.True(window.Find<Border>("RecordingWarning")!.IsVisible);
        Assert.Contains("not writable", model.Broadcast.RecordingStatus, StringComparison.Ordinal);
        await model.Broadcast.StopCommand.ExecuteAsync(null);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Recording_choice_and_folder_survive_a_restart_and_can_be_reset()
    {
        var store = new MemoryAppSettings { Settings = new(RecordBroadcast: false, RecordingsFolder: "/srv/shows") };
        var folders = new FakeFolders();
        var settings = new GeneralSettingsViewModel(store, new FixedTray(), folders);
        settings.RecordBroadcast = true; // Before the saved settings are read: this choice wins.
        await settings.LoadCommand.ExecuteAsync(null);
        Assert.True(settings.RecordBroadcast);
        Assert.Equal("/srv/shows", settings.RecordingsFolder);
        Assert.False(settings.IsDefaultRecordingsFolder);
        await UntilAsync(() => store.Settings.RecordBroadcast);
        settings.OpenRecordingsFolderCommand.Execute(null);
        Assert.Equal(["/srv/shows"], folders.Opened);
        Assert.Equal("", settings.FolderError);
        folders.Fail = true;
        settings.OpenRecordingsFolderCommand.Execute(null);
        Assert.Contains("could not be opened", settings.FolderError, StringComparison.Ordinal);
        await settings.ResetRecordingsFolderCommand.ExecuteAsync(null);
        Assert.True(settings.IsDefaultRecordingsFolder);
        Assert.Equal(RecordingFiles.DefaultFolder, settings.RecordingsFolder);
        Assert.Null(store.Settings.RecordingsFolder);
        Assert.Equal("", settings.FolderError);

        var restarted = new GeneralSettingsViewModel(new MemoryAppSettings { Settings = new(RecordBroadcast: true) }, new FixedTray());
        await restarted.LoadCommand.ExecuteAsync(null);
        Assert.True(restarted.RecordBroadcast);
        Assert.Equal(RecordingFiles.DefaultFolder, restarted.RecordingsFolder);
    }

    [AvaloniaFact]
    public async Task Keyboard_can_start_and_stop_the_broadcast()
    {
        var profile = TestProfiles.Valid();
        using var host = CreateHost(profile, new FakeEncoder(), new Confirmation { Allow = true });
        var window = host.Services.GetRequiredService<MainWindow>();
        window.Show();
        var model = host.Services.GetRequiredService<MainViewModel>();
        await model.Profiles.LoadCommand.ExecuteAsync(null);
        await model.Audio.RefreshCommand.ExecuteAsync(null);
        model.Profiles.SelectedProfile = profile;
        model.Audio.SelectedInput = model.Audio.Inputs[0];
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.Find<Button>("GoLiveButton")!.Focus());
        window.KeyPress(Key.Enter, Avalonia.Input.RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, Avalonia.Input.RawInputModifiers.None, PhysicalKey.Enter, null);
        await UntilAsync(() => model.Broadcast.State == BroadcastState.Live);
        Assert.True(window.Find<Button>("StopBroadcastButton")!.Focus());
        window.KeyPress(Key.Enter, Avalonia.Input.RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, Avalonia.Input.RawInputModifiers.None, PhysicalKey.Enter, null);
        await UntilAsync(() => model.Broadcast.State == BroadcastState.Idle);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Real_confirmation_dialog_defaults_to_keep_and_escape_does_not_stop()
    {
        var window = new Window();
        window.Show();
        var confirmation = new BroadcastConfirmation { Owner = window };
        var pending = confirmation.ConfirmStopAsync(false);
        var dialog = Assert.Single(window.OwnedWindows);
        dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.False(await pending);
        pending = confirmation.ConfirmStopAsync(true);
        dialog = Assert.Single(window.OwnedWindows);
        Assert.Equal("Stop broadcast and quit?", dialog.Title);
        var panel = Assert.IsType<StackPanel>(dialog.Content);
        var buttons = Assert.IsType<StackPanel>(panel.Children[1]);
        Assert.True(Assert.IsType<Button>(buttons.Children[1]).Focus());
        dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.True(await pending);
        Assert.True(window.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Confirmation_brings_a_hidden_window_back_as_it_was()
    {
        var window = new Window();
        window.Show();
        window.WindowState = WindowState.Maximized;
        window.Hide();
        var confirmation = new BroadcastConfirmation { Owner = window };

        var pending = confirmation.ConfirmStopAsync(false);

        Assert.True(window.IsVisible);
        Assert.Equal(WindowState.Maximized, window.WindowState);
        var dialog = Assert.Single(window.OwnedWindows);
        dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.False(await pending);
        Assert.Equal(WindowState.Maximized, window.WindowState);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Closing_live_window_can_be_cancelled_then_confirmed_and_stops_encoder()
    {
        var profile = TestProfiles.Valid();
        var encoder = new FakeEncoder();
        var confirmation = new Confirmation();
        using var host = CreateHost(profile, encoder, confirmation);
        var window = host.Services.GetRequiredService<MainWindow>();
        window.Show();
        var model = host.Services.GetRequiredService<MainViewModel>();
        await model.Profiles.LoadCommand.ExecuteAsync(null);
        await model.Audio.RefreshCommand.ExecuteAsync(null);
        model.Profiles.SelectedProfile = profile;
        model.Audio.SelectedOutput = model.Audio.Outputs[0];
        await model.Broadcast.GoLiveCommand.ExecuteAsync(null);
        await UntilAsync(() => model.Broadcast.State == BroadcastState.Live);
        window.Close();
        await UntilAsync(() => confirmation.Requests == 1);
        Assert.True(window.IsVisible);
        Assert.True(model.Broadcast.HasActiveBroadcast);
        Assert.True(confirmation.LastClosing);
        confirmation.Allow = true;
        window.Close();
        await UntilAsync(() => !window.IsVisible);
        Assert.False(model.Broadcast.HasActiveBroadcast);
        Assert.Equal(1, encoder.Session.Disposals);
    }

    [AvaloniaFact]
    public async Task Closing_to_the_tray_keeps_broadcasting_and_quit_asks_first()
    {
        var profile = TestProfiles.Valid();
        var encoder = new FakeEncoder();
        var confirmation = new Confirmation();
        using var host = CreateHost(profile, encoder, confirmation, services =>
            services.AddSingleton<Tropicast.Station.Core.Settings.IAppSettingsStore>(new MemoryAppSettings
            {
                Settings = new(KeepInTray: true, TrayNoticeShown: true, Consent: TestHost.Accepted),
            }));
        var window = host.Services.GetRequiredService<MainWindow>();
        window.Show();
        var model = host.Services.GetRequiredService<MainViewModel>();
        await model.Settings.LoadCommand.ExecuteAsync(null);
        using var tray = new BroadcastTray(window, model.Broadcast);
        window.Tray = tray;
        await model.Profiles.LoadCommand.ExecuteAsync(null);
        await model.Audio.RefreshCommand.ExecuteAsync(null);
        model.Profiles.SelectedProfile = profile;
        model.Audio.SelectedOutput = model.Audio.Outputs[0];
        await model.Broadcast.GoLiveCommand.ExecuteAsync(null);
        await UntilAsync(() => model.Broadcast.State == BroadcastState.Live);

        window.Close();
        await UntilAsync(() => !window.IsVisible);
        Assert.Equal(0, confirmation.Requests);
        Assert.Equal(BroadcastState.Live, model.Broadcast.State);
        Assert.True(tray.Item("Stop broadcast").IsEnabled);

        tray.Item("Stop broadcast").Command!.Execute(null);
        await UntilAsync(() => confirmation.Requests == 1);
        Assert.Equal(BroadcastState.Live, model.Broadcast.State);

        tray.Item("Quit Tropicast Station").Command!.Execute(null);
        await UntilAsync(() => confirmation.Requests == 2);
        Assert.True(window.IsVisible);
        Assert.True(model.Broadcast.HasActiveBroadcast);

        confirmation.Allow = true;
        tray.Item("Quit Tropicast Station").Command!.Execute(null);
        await UntilAsync(() => !model.Broadcast.HasActiveBroadcast && !window.IsVisible);
        Assert.Equal(1, encoder.Session.Disposals);
    }

    [AvaloniaFact]
    public async Task Encoder_error_is_visible_and_unlocks_profile_and_audio_selection()
    {
        var profile = TestProfiles.Valid();
        var encoder = new FakeEncoder { StartError = new TropicastSourceException(ConnectionTestStatus.AuthenticationFailed, "Authentication failed.") };
        using var host = CreateHost(profile, encoder, new Confirmation());
        var window = host.Services.GetRequiredService<MainWindow>();
        window.Show();
        var model = host.Services.GetRequiredService<MainViewModel>();
        await model.Profiles.LoadCommand.ExecuteAsync(null);
        await model.Audio.RefreshCommand.ExecuteAsync(null);
        model.Profiles.SelectedProfile = profile;
        model.Audio.SelectedInput = model.Audio.Inputs[0];
        await model.Broadcast.GoLiveCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(BroadcastState.Error, model.Broadcast.State);
        Assert.Contains("Authentication", model.Broadcast.Status, StringComparison.Ordinal);
        Assert.True(model.Profiles.CanManage);
        Assert.True(model.Audio.CanChoose);
        Assert.True(model.Broadcast.GoLiveCommand.CanExecute(null));
        Assert.Equal("Error", window.Find<TextBlock>("BroadcastState")!.Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Reconnecting_shows_countdown_retry_now_and_retains_meters_and_settings_locks()
    {
        var profile = TestProfiles.Valid();
        var encoder = new FakeEncoder();
        var confirmation = new Confirmation { Allow = true };
        using var host = CreateHost(profile, encoder, confirmation);
        var window = host.Services.GetRequiredService<MainWindow>();
        window.Width = 640;
        window.Height = 420;
        window.Show();
        var model = host.Services.GetRequiredService<MainViewModel>();
        using var tray = new BroadcastTray(window, model.Broadcast);
        await model.Profiles.LoadCommand.ExecuteAsync(null);
        await model.Audio.RefreshCommand.ExecuteAsync(null);
        model.Profiles.SelectedProfile = profile;
        model.Audio.SelectedInput = model.Audio.Inputs[0];
        await model.Broadcast.GoLiveCommand.ExecuteAsync(null);
        await UntilAsync(() => model.Broadcast.State == BroadcastState.Live);
        encoder.StartError = new IOException("Server unavailable.");
        encoder.Session.Fail();
        await UntilAsync(() => model.Broadcast.State == BroadcastState.Reconnecting);
        Assert.True(model.Audio.IsCapturing);
        Assert.True(model.Audio.Levels.IsActive);
        Assert.False(model.Audio.CanChoose);
        Assert.False(model.Profiles.CanManage);
        Assert.True(window.Find<Button>("RetryNowButton")!.IsVisible);
        Assert.Matches(@"^Attempt [1-9][0-9]* in [0-9]+ seconds\.$", window.Find<TextBlock>("ReconnectCountdown")!.Text!);
        window.UpdateLayout();
        var stop = window.Find<Button>("StopBroadcastButton")!;
        var bottom = stop.TranslatePoint(new Point(0, stop.Bounds.Height), window);
        Assert.NotNull(bottom);
        Assert.InRange(bottom.Value.Y, 0, window.ClientSize.Height);
        Assert.Contains("Reconnecting", Assert.Single(TrayIcon.GetIcons(Application.Current!)!).ToolTipText!, StringComparison.Ordinal);
        encoder.StartError = null;
        await model.Broadcast.RetryNowCommand.ExecuteAsync(null);
        await UntilAsync(() => model.Broadcast.State == BroadcastState.Live);
        Assert.Contains("Reconnects: 1", model.Broadcast.Diagnostics, StringComparison.Ordinal);
        Assert.False(window.Find<Button>("RetryNowButton")!.IsEffectivelyVisible);
        encoder.Session.Fail();
        await UntilAsync(() => model.Broadcast.State == BroadcastState.Reconnecting);
        await model.Broadcast.StopCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, confirmation.Requests);
        Assert.Equal(BroadcastState.Idle, model.Broadcast.State);
        Assert.False(model.Audio.IsCapturing);
        Assert.True(model.Audio.CanChoose);
        window.Close();
    }

    private static Microsoft.Extensions.Hosting.IHost CreateHost(ConnectionProfile profile, FakeEncoder encoder, Confirmation confirmation,
        Action<IServiceCollection>? more = null)
    {
        var secrets = new MemorySecrets();
        secrets.Items[profile.Id] = "test-only";
        return TestHost.Create([], services =>
        {
            services.AddSingleton<IProfileStore>(new MemoryProfiles { Items = [profile] });
            services.AddSingleton<ISecretStore>(secrets);
            services.AddSingleton<IAudioCaptureProvider, ToneAudioCaptureProvider>();
            services.AddSingleton<IBroadcastEncoder>(encoder);
            services.AddSingleton<IBroadcastConfirmation>(confirmation);
            more?.Invoke(services);
        });
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        while (!condition())
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20, deadline.Token);
        }
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class Confirmation : IBroadcastConfirmation
    {
        internal bool Allow { get; set; }
        internal int Requests { get; private set; }
        internal bool LastClosing { get; private set; }
        public Task<bool> ConfirmStopAsync(bool closing)
        {
            Requests++;
            LastClosing = closing;
            return Task.FromResult(Allow);
        }
    }

    private sealed class FakeRecorder : IBroadcastRecorder
    {
        internal List<string> Paths { get; } = [];
        internal Session Session { get; private set; } = new();
        internal IOException? StartError { get; set; }
        public Task<IEncoderSession> StartAsync(string path, EncoderOptions options, CancellationToken cancellationToken = default)
        {
            if (StartError is { } error)
            {
                return Task.FromException<IEncoderSession>(error);
            }
            Paths.Add(path);
            Session = new();
            return Task.FromResult<IEncoderSession>(Session);
        }
    }

    private sealed class FakeFolders : IFolderLauncher
    {
        internal List<string> Opened { get; } = [];
        internal bool Fail { get; set; }
        public void Open(string folder)
        {
            if (Fail)
            {
                throw new IOException("Denied.");
            }
            Opened.Add(folder);
        }
    }

    private sealed class FixedTray : ITraySupport
    {
        public Task<bool> IsAvailableAsync() => Task.FromResult(true);
    }

    private sealed class FakeEncoder : IBroadcastEncoder
    {
        internal Session Session { get; private set; } = new();
        internal IOException? StartError { get; set; }
        internal EncoderOptions? Options { get; private set; }
        public Task<IEncoderSession> StartAsync(BroadcastTarget target, EncoderOptions? options = null, CancellationToken cancellationToken = default)
        {
            if (StartError is { } error)
            {
                return Task.FromException<IEncoderSession>(error);
            }
            Session = new();
            Options = options;
            return Task.FromResult<IEncoderSession>(Session);
        }
    }

    private sealed class Session : IEncoderSession
    {
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private EncoderSnapshot _snapshot = new(EncoderState.Starting, "Starting", 0);
        internal int Disposals { get; private set; }
        public EncoderSnapshot Snapshot => Volatile.Read(ref _snapshot);
        public Task Completion => _completion.Task;
        public void Submit(PcmFrame frame) => Volatile.Write(ref _snapshot, new(EncoderState.Streaming, "Live", frame.Data.Length));
        internal void Fail()
        {
            Volatile.Write(ref _snapshot, new(EncoderState.Failed, "Connection lost.", 0));
            _completion.TrySetException(new IOException("Connection lost."));
        }
        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            _completion.TrySetResult();
            return Task.CompletedTask;
        }
        public async ValueTask DisposeAsync()
        {
            Disposals++;
            await StopAsync(TestContext.Current.CancellationToken);
            await Completion;
        }
    }
}
