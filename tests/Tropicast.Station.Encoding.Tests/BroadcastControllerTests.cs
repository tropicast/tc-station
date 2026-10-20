using Microsoft.Extensions.Logging.Abstractions;
using Tropicast.Station.Audio;
using Tropicast.Station.Core.Broadcasting;
using Tropicast.Station.Infrastructure;
using Tropicast.Station.Core.Profiles;

namespace Tropicast.Station.Encoding.Tests;

public sealed class BroadcastControllerTests
{
    [Fact]
    public async Task Profile_source_start_live_stop_owns_both_capture_and_encoder()
    {
        var tone = new ToneAudioCaptureProvider();
        await using var capture = new AudioCaptureService(tone, NullLogger<AudioCaptureService>.Instance);
        var encoder = new MemoryEncoder();
        using var controller = Create(capture, encoder);
        var states = new List<BroadcastState>();
        controller.Changed += (_, e) =>
        {
            lock (states)
            {
                states.Add(e.Snapshot.State);
            }
        };
        await controller.StartAsync(Guid.NewGuid(), (await tone.GetDevicesAsync(TestContext.Current.CancellationToken))[0].Id,
            cancellationToken: TestContext.Current.CancellationToken);
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Live);
        Assert.True(encoder.Session.Frames > 0);
        Assert.True(capture.Snapshot.IsCapturing);
        await Task.Delay(250, TestContext.Current.CancellationToken);
        Assert.True(controller.Snapshot.Elapsed > TimeSpan.Zero);
        await controller.StopAsync(TestContext.Current.CancellationToken);
        Assert.False(capture.Snapshot.IsCapturing);
        Assert.Equal(BroadcastState.Idle, controller.Snapshot.State);
        Assert.Equal(1, encoder.Session.Disposals);
        Assert.Contains(BroadcastState.Connecting, states);
        Assert.Contains(BroadcastState.Stopping, states);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Device_removal_or_encoder_failure_stops_both_and_shows_error(bool deviceRemoval)
    {
        var tone = new ToneAudioCaptureProvider();
        await using var capture = new AudioCaptureService(tone, NullLogger<AudioCaptureService>.Instance);
        var encoder = new MemoryEncoder();
        using var controller = Create(capture, encoder);
        await controller.StartAsync(Guid.NewGuid(), (await tone.GetDevicesAsync(TestContext.Current.CancellationToken))[0].Id,
            cancellationToken: TestContext.Current.CancellationToken);
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Live);
        if (deviceRemoval)
        {
            tone.SetDevices([]);
        }
        else
        {
            encoder.Session.Fail(new EncoderException("Permanent encoder failure: lost the configured encoder."));
        }
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Error);
        Assert.False(capture.Snapshot.IsCapturing);
        Assert.False(controller.Snapshot.IsActive);
        Assert.Equal(1, encoder.Session.Disposals);
        Assert.Contains(deviceRemoval ? "disconnect" : "lost", controller.Snapshot.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Stop_during_connect_cancels_without_starting_capture()
    {
        await using var capture = new AudioCaptureService(new ToneAudioCaptureProvider(), NullLogger<AudioCaptureService>.Instance);
        var targets = new WaitingTargets();
        using var controller = new BroadcastController(capture, targets, new MemoryEncoder(), NullLogger<BroadcastController>.Instance);
        var start = controller.StartAsync(Guid.NewGuid(), "unused", cancellationToken: TestContext.Current.CancellationToken);
        await targets.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(BroadcastState.Connecting, controller.Snapshot.State);
        await controller.StopAsync(TestContext.Current.CancellationToken);
        await start;
        Assert.Equal(BroadcastState.Idle, controller.Snapshot.State);
        Assert.False(capture.Snapshot.IsCapturing);
    }

    [Fact]
    public async Task Failed_capture_start_does_not_reserve_encoder_and_manual_retry_can_start()
    {
        var tone = new ToneAudioCaptureProvider();
        await using var capture = new AudioCaptureService(tone, NullLogger<AudioCaptureService>.Instance);
        var encoder = new MemoryEncoder();
        using var controller = Create(capture, encoder);
        await controller.StartAsync(Guid.NewGuid(), "missing", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(BroadcastState.Error, controller.Snapshot.State);
        Assert.Equal(0, encoder.Session.Disposals);
        await controller.StartAsync(Guid.NewGuid(), (await tone.GetDevicesAsync(TestContext.Current.CancellationToken))[0].Id,
            cancellationToken: TestContext.Current.CancellationToken);
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Live);
        controller.Dispose();
        Assert.False(capture.Snapshot.IsCapturing);
        Assert.Equal(1, encoder.Session.Disposals);
    }

    [Fact]
    public async Task Callback_submit_failure_is_observed_without_throwing_into_capture_thread()
    {
        var tone = new ToneAudioCaptureProvider();
        await using var capture = new AudioCaptureService(tone, NullLogger<AudioCaptureService>.Instance);
        var encoder = new MemoryEncoder { RejectFrames = true };
        using var controller = Create(capture, encoder);
        await controller.StartAsync(Guid.NewGuid(), (await tone.GetDevicesAsync(TestContext.Current.CancellationToken))[0].Id,
            cancellationToken: TestContext.Current.CancellationToken);
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Error);
        Assert.Contains("queue", controller.Snapshot.Message, StringComparison.Ordinal);
        Assert.False(capture.Snapshot.IsCapturing);
    }

    [Fact]
    public async Task Transient_loss_keeps_capture_and_meters_recovers_and_counts_downtime()
    {
        await using var capture = new AudioCaptureService(new ToneAudioCaptureProvider(), NullLogger<AudioCaptureService>.Instance);
        var encoder = new RetryingEncoder();
        using var controller = Create(capture, encoder);
        await controller.StartAsync(Guid.NewGuid(), "demo-input", cancellationToken: TestContext.Current.CancellationToken);
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Live);
        encoder.Session.Fail();
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Reconnecting);
        Assert.True(capture.Snapshot.IsCapturing);
        Assert.True(capture.Levels.Read().IsActive);
        Assert.Equal(1, controller.Snapshot.RetryAttempt);
        Assert.InRange(controller.Snapshot.RetryIn.TotalSeconds, 0.5, 1.2);
        var elapsed = controller.Snapshot.Elapsed;
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Live);
        Assert.Equal(2, encoder.Starts);
        Assert.Equal(1, controller.Snapshot.ReconnectCount);
        Assert.True(controller.Snapshot.Downtime >= TimeSpan.FromMilliseconds(700));
        Assert.True(controller.Snapshot.Elapsed < elapsed + TimeSpan.FromSeconds(1));
        Assert.Equal(0, controller.Snapshot.RetryAttempt);
        Assert.False(controller.Snapshot.IsRetryConnecting);
        encoder.Session.Fail();
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Reconnecting);
        Assert.Equal(1, controller.Snapshot.RetryAttempt); // Recovery resets consecutive backoff.
        await controller.RetryNowAsync(TestContext.Current.CancellationToken);
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Live);
        Assert.Equal(2, controller.Snapshot.ReconnectCount);
        await controller.StopAsync(TestContext.Current.CancellationToken);
        var downtime = controller.Snapshot.Downtime;
        await Task.Delay(250, TestContext.Current.CancellationToken);
        Assert.Equal(downtime, controller.Snapshot.Downtime);
        await controller.StartAsync(Guid.NewGuid(), "demo-input", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(0, controller.Snapshot.ReconnectCount);
        Assert.Equal(TimeSpan.Zero, controller.Snapshot.Downtime);
    }

    [Fact]
    public async Task Capture_and_reconnect_use_the_saved_profile_quality_and_metadata()
    {
        var profile = new ConnectionProfile(Guid.NewGuid(), "Saved settings", "127.0.0.1", 8000, "/settings.mp3",
            BitrateKbps: 320, SampleRate: 48000, Channels: 1, StreamName: "Saved station");
        await using var capture = new AudioCaptureService(new ToneAudioCaptureProvider(), NullLogger<AudioCaptureService>.Instance);
        var encoder = new RetryingEncoder();
        using var controller = new BroadcastController(capture, new FixedTargets(profile), encoder,
            NullLogger<BroadcastController>.Instance);
        await controller.StartAsync(profile.Id, "demo-input", cancellationToken: TestContext.Current.CancellationToken);
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Live);
        encoder.Session.Fail();
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Reconnecting);
        await controller.RetryNowAsync(TestContext.Current.CancellationToken);
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Live);
        Assert.Equal(2, encoder.Requests.Count);
        Assert.All(encoder.Requests, request =>
        {
            Assert.Equal(profile, request.Target.Profile);
            Assert.Equal(320, request.Options.BitrateKbps);
            Assert.Equal(new AudioFormat(48000, 1), request.Options.Format);
        });
        Assert.Equal(new AudioFormat(48000, 1), encoder.Session.LastFormat);
    }

    [Fact]
    public async Task A_refused_station_password_is_renewed_once_and_the_broadcast_goes_live()
    {
        await using var capture = new AudioCaptureService(new ToneAudioCaptureProvider(), NullLogger<AudioCaptureService>.Instance);
        var encoder = new RetryingEncoder
        {
            StartError = attempt => attempt == 1
                ? new TropicastSourceException(ConnectionTestStatus.AuthenticationFailed, "Authentication failed.") : null,
        };
        var targets = new RenewingTargets();
        using var controller = new BroadcastController(capture, targets, encoder, NullLogger<BroadcastController>.Instance);
        await controller.StartAsync(Guid.NewGuid(), "demo-input", cancellationToken: TestContext.Current.CancellationToken);
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Live);
        Assert.Equal(1, targets.Renewals);
        Assert.Equal(["stored", "renewed-1"], encoder.Requests.Select(r => r.Target.Password));
        await controller.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_renewed_password_that_is_refused_again_ends_with_the_error()
    {
        await using var capture = new AudioCaptureService(new ToneAudioCaptureProvider(), NullLogger<AudioCaptureService>.Instance);
        var encoder = new RetryingEncoder
        {
            StartError = _ => new TropicastSourceException(ConnectionTestStatus.AuthenticationFailed, "Authentication failed."),
        };
        var targets = new RenewingTargets();
        using var controller = new BroadcastController(capture, targets, encoder, NullLogger<BroadcastController>.Instance);
        await controller.StartAsync(Guid.NewGuid(), "demo-input", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(BroadcastState.Error, controller.Snapshot.State);
        Assert.Contains("Authentication", controller.Snapshot.Message, StringComparison.Ordinal);
        Assert.Equal(1, targets.Renewals);
        Assert.Equal(2, encoder.Starts);
        Assert.False(capture.Snapshot.IsCapturing);
    }

    [Fact]
    public async Task Initial_unreachable_server_retries_with_capture_but_auth_on_retry_is_terminal()
    {
        await using var capture = new AudioCaptureService(new ToneAudioCaptureProvider(), NullLogger<AudioCaptureService>.Instance);
        var encoder = new RetryingEncoder
        {
            StartError = attempt => new TropicastSourceException(attempt == 1
                ? ConnectionTestStatus.Unreachable : ConnectionTestStatus.AuthenticationFailed,
                attempt == 1 ? "Server unavailable." : "Authentication failed. Check the source password."),
        };
        using var controller = Create(capture, encoder);
        await controller.StartAsync(Guid.NewGuid(), "demo-input", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(BroadcastState.Reconnecting, controller.Snapshot.State);
        Assert.True(capture.Snapshot.IsCapturing);
        await controller.RetryNowAsync(TestContext.Current.CancellationToken);
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Error);
        Assert.Equal(2, encoder.Starts);
        Assert.Contains("Authentication", controller.Snapshot.Message, StringComparison.Ordinal);
        Assert.False(capture.Snapshot.IsCapturing);
        await Task.Delay(1200, TestContext.Current.CancellationToken);
        Assert.Equal(2, encoder.Starts);
    }

    [Fact]
    public async Task Stop_during_backoff_prevents_retry_and_device_loss_is_terminal()
    {
        var tone = new ToneAudioCaptureProvider();
        await using var capture = new AudioCaptureService(tone, NullLogger<AudioCaptureService>.Instance);
        var encoder = new RetryingEncoder { StartError = _ => new IOException("Network unavailable.") };
        using var controller = Create(capture, encoder);
        await controller.StartAsync(Guid.NewGuid(), "demo-input", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(BroadcastState.Reconnecting, controller.Snapshot.State);
        await controller.StopAsync(TestContext.Current.CancellationToken);
        await Task.Delay(1300, TestContext.Current.CancellationToken);
        Assert.Equal(1, encoder.Starts);
        Assert.False(capture.Snapshot.IsCapturing);
        await controller.StartAsync(Guid.NewGuid(), "demo-input", cancellationToken: TestContext.Current.CancellationToken);
        tone.SetDevices([]);
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Error);
        Assert.Equal(2, encoder.Starts);
        Assert.Contains("disconnect", controller.Snapshot.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Stop_cancels_an_inflight_reconnect_handshake_without_deadlock()
    {
        await using var capture = new AudioCaptureService(new ToneAudioCaptureProvider(), NullLogger<AudioCaptureService>.Instance);
        var encoder = new RetryingEncoder { BlockRetry = true };
        using var controller = Create(capture, encoder);
        await controller.StartAsync(Guid.NewGuid(), "demo-input", cancellationToken: TestContext.Current.CancellationToken);
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Live);
        encoder.Session.Fail();
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Reconnecting);
        await controller.RetryNowAsync(TestContext.Current.CancellationToken);
        await UntilAsync(() => controller.Snapshot.IsRetryConnecting);
        await controller.StopAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.Equal(BroadcastState.Idle, controller.Snapshot.State);
        Assert.False(capture.Snapshot.IsCapturing);
    }

    [Fact]
    public async Task Repeated_transient_failures_increase_attempts_and_retry_now_skips_wait()
    {
        await using var capture = new AudioCaptureService(new ToneAudioCaptureProvider(), NullLogger<AudioCaptureService>.Instance);
        var encoder = new RetryingEncoder { StartError = _ => new IOException("Network unavailable.") };
        using var controller = Create(capture, encoder);
        await controller.StartAsync(Guid.NewGuid(), "demo-input", cancellationToken: TestContext.Current.CancellationToken);
        for (var attempt = 1; attempt <= 6; attempt++)
        {
            await UntilAsync(() => controller.Snapshot.RetryAttempt == attempt);
            var nominal = Math.Min(30, Math.Pow(2, attempt - 1));
            Assert.InRange(controller.Snapshot.RetryIn.TotalSeconds, nominal * 0.8 - 0.3, Math.Min(30, nominal * 1.2));
            await controller.RetryNowAsync(TestContext.Current.CancellationToken);
        }
        await UntilAsync(() => encoder.Starts == 7);
        Assert.True(capture.Levels.Read().IsActive);
    }

    [Theory]
    [InlineData(ConnectionTestStatus.AuthenticationFailed, false)]
    [InlineData(ConnectionTestStatus.TlsFailed, false)]
    [InlineData(ConnectionTestStatus.MountInUse, false)]
    [InlineData(ConnectionTestStatus.Rejected, false)]
    [InlineData(ConnectionTestStatus.Unreachable, true)]
    [InlineData(ConnectionTestStatus.TimedOut, true)]
    public void Typed_source_status_controls_retry_not_message_text(ConnectionTestStatus status, bool retry)
        => Assert.Equal(retry, BroadcastController.CanRetry(new TropicastSourceException(status, "arbitrary redacted message")));

    [Fact]
    public void Backoff_doubles_has_jitter_and_caps_at_thirty_seconds()
    {
        for (var attempt = 1; attempt <= 10; attempt++)
        {
            var nominal = Math.Min(30, Math.Pow(2, attempt - 1));
            Assert.Equal(nominal * 0.8, BroadcastController.Backoff(attempt, 0).TotalSeconds, precision: 6);
            Assert.Equal(nominal, BroadcastController.Backoff(attempt, 0.5).TotalSeconds, precision: 6);
            Assert.Equal(Math.Min(30, nominal * 1.2), BroadcastController.Backoff(attempt, 1).TotalSeconds, precision: 6);
        }
        Assert.False(BroadcastController.CanRetry(new EncoderException("Encoder queue overrun.")));
        Assert.True(BroadcastController.CanRetry(new IOException("Unexpected child exit.")));
    }

    private static bool BothLive(BroadcastController controller)
        => controller.Snapshot.Outputs is { Count: 2 } outputs && outputs.All(o => o.State == BroadcastOutputState.Live);

    private static ConnectionProfile DualProfile() => new(Guid.NewGuid(), "Dual", "127.0.0.1", 8000, "/stations/42/live.mp3",
        PublishOpus: true, OpusBitrateKbps: 48);

    [Fact]
    public async Task Opus_output_is_published_alongside_MP3_from_one_capture()
    {
        var profile = DualProfile();
        await using var capture = new AudioCaptureService(new ToneAudioCaptureProvider(), NullLogger<AudioCaptureService>.Instance);
        var encoder = new MountEncoder();
        using var controller = new BroadcastController(capture, new FixedTargets(profile), encoder, NullLogger<BroadcastController>.Instance);
        await controller.StartAsync(profile.Id, "demo-input", cancellationToken: TestContext.Current.CancellationToken);
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Live && BothLive(controller));
        Assert.Equal("Live — publishing audio to Tropicast.", controller.Snapshot.Message);
        Assert.Equal(["MP3 /stations/42/live.mp3", "Opus /stations/42/live.opus"],
            controller.Snapshot.Outputs!.Select(o => $"{o.Codec} {o.Mount}"));
        var mp3 = encoder.Requests.Single(r => r.Target.Profile.Mount.EndsWith(".mp3", StringComparison.Ordinal));
        var opus = encoder.Requests.Single(r => r.Target.Profile.Mount.EndsWith(".opus", StringComparison.Ordinal));
        Assert.Equal((EncoderCodec.Mp3, 128), (mp3.Options.Codec, mp3.Options.BitrateKbps));
        Assert.Equal((EncoderCodec.Opus, 48), (opus.Options.Codec, opus.Options.BitrateKbps));
        Assert.Equal(mp3.Options.Format, opus.Options.Format);
        Assert.Equal("audio/ogg", opus.Target.Profile.ContentType);
        Assert.True(encoder.Sessions["/stations/42/live.mp3"].Frames > 0);
        Assert.True(encoder.Sessions["/stations/42/live.opus"].Frames > 0);
        await controller.StopAsync(TestContext.Current.CancellationToken);
        Assert.All(encoder.Sessions.Values, s => Assert.Equal(1, s.Disposals));
    }

    [Fact]
    public async Task Rejected_Opus_output_does_not_stop_MP3()
    {
        var profile = DualProfile();
        await using var capture = new AudioCaptureService(new ToneAudioCaptureProvider(), NullLogger<AudioCaptureService>.Instance);
        var encoder = new MountEncoder
        {
            StartError = (mount, _) => mount.EndsWith(".opus", StringComparison.Ordinal)
                ? new TropicastSourceException(ConnectionTestStatus.AuthenticationFailed, "Authentication failed. Check the source username and password.")
                : null,
        };
        using var controller = new BroadcastController(capture, new FixedTargets(profile), encoder, NullLogger<BroadcastController>.Instance);
        await controller.StartAsync(profile.Id, "demo-input", cancellationToken: TestContext.Current.CancellationToken);
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Live);
        var outputs = controller.Snapshot.Outputs!;
        Assert.Equal(BroadcastOutputState.Live, outputs[0].State);
        Assert.Equal(BroadcastOutputState.Failed, outputs[1].State);
        Assert.Contains("Opus: Authentication failed", controller.Snapshot.Message, StringComparison.Ordinal);
        await Task.Delay(1300, TestContext.Current.CancellationToken);
        Assert.Equal(1, encoder.Starts["/stations/42/live.opus"]);
        Assert.True(capture.Snapshot.IsCapturing);
    }

    [Fact]
    public async Task Each_output_reconnects_on_its_own()
    {
        var profile = DualProfile();
        await using var capture = new AudioCaptureService(new ToneAudioCaptureProvider(), NullLogger<AudioCaptureService>.Instance);
        var encoder = new MountEncoder();
        using var controller = new BroadcastController(capture, new FixedTargets(profile), encoder, NullLogger<BroadcastController>.Instance);
        await controller.StartAsync(profile.Id, "demo-input", cancellationToken: TestContext.Current.CancellationToken);
        await UntilAsync(() => BothLive(controller));
        encoder.Sessions["/stations/42/live.opus"].Fail();
        await UntilAsync(() => controller.Snapshot.Outputs![1].State == BroadcastOutputState.Reconnecting);
        Assert.Equal(BroadcastState.Live, controller.Snapshot.State);
        Assert.Equal(BroadcastOutputState.Live, controller.Snapshot.Outputs![0].State);
        await UntilAsync(() => controller.Snapshot.Outputs![1].State == BroadcastOutputState.Live);
        Assert.Equal(2, encoder.Starts["/stations/42/live.opus"]);
        Assert.Equal(1, encoder.Starts["/stations/42/live.mp3"]);
        Assert.Equal(1, controller.Snapshot.ReconnectCount);
        Assert.Equal(TimeSpan.Zero, controller.Snapshot.Downtime);
    }

    [Fact]
    public async Task Broadcast_fails_only_when_every_output_failed()
    {
        var profile = DualProfile();
        await using var capture = new AudioCaptureService(new ToneAudioCaptureProvider(), NullLogger<AudioCaptureService>.Instance);
        var encoder = new MountEncoder();
        using var controller = new BroadcastController(capture, new FixedTargets(profile), encoder, NullLogger<BroadcastController>.Instance);
        await controller.StartAsync(profile.Id, "demo-input", cancellationToken: TestContext.Current.CancellationToken);
        await UntilAsync(() => BothLive(controller));
        encoder.Sessions["/stations/42/live.mp3"].Fail(new EncoderException("Permanent MP3 failure."));
        await UntilAsync(() => controller.Snapshot.Outputs![0].State == BroadcastOutputState.Failed);
        Assert.Equal(BroadcastState.Live, controller.Snapshot.State);
        encoder.Sessions["/stations/42/live.opus"].Fail(new EncoderException("Permanent Opus failure."));
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Error);
        Assert.Equal("Permanent MP3 failure.", controller.Snapshot.Message);
        Assert.False(capture.Snapshot.IsCapturing);
    }

    internal sealed class MountEncoder : IBroadcastEncoder
    {
        private readonly object _sync = new();
        internal List<(BroadcastTarget Target, EncoderOptions Options)> Requests { get; } = [];
        internal Dictionary<string, MemoryEncoderSession> Sessions { get; } = [];
        internal Dictionary<string, int> Starts { get; } = [];
        internal Func<string, int, IOException?>? StartError { get; init; }

        public Task<IEncoderSession> StartAsync(BroadcastTarget target, EncoderOptions? options = null, CancellationToken cancellationToken = default)
        {
            var mount = target.Profile.Mount;
            lock (_sync)
            {
                Requests.Add((target, options!));
                Starts[mount] = Starts.GetValueOrDefault(mount) + 1;
                if (StartError?.Invoke(mount, Starts[mount]) is { } error)
                {
                    throw error;
                }
                var session = new MemoryEncoderSession();
                Sessions[mount] = session;
                return Task.FromResult<IEncoderSession>(session);
            }
        }
    }

    [Fact]
    public async Task Connect_and_each_reconnect_fade_in_from_silence()
    {
        await using var capture = new AudioCaptureService(new ToneAudioCaptureProvider(), NullLogger<AudioCaptureService>.Instance);
        var encoder = new RetryingEncoder();
        using var controller = Create(capture, encoder, TimeSpan.FromMilliseconds(300));
        await controller.StartAsync(Guid.NewGuid(), "demo-input", cancellationToken: TestContext.Current.CancellationToken);
        var first = encoder.Session;
        await UntilAsync(() => first.Peaks.Length > 0 && first.Peaks[^1] > 0.19f);
        AssertFadesIn(first.Peaks);
        first.Fail();
        await UntilAsync(() => encoder.Starts == 2);
        var second = encoder.Session;
        await UntilAsync(() => second.Peaks.Length > 0 && second.Peaks[^1] > 0.19f);
        AssertFadesIn(second.Peaks);
        await controller.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Stop_fades_out_to_silence_before_disconnecting()
    {
        var tone = new ToneAudioCaptureProvider();
        await using var capture = new AudioCaptureService(tone, NullLogger<AudioCaptureService>.Instance);
        var encoder = new MemoryEncoder();
        using var controller = Create(capture, encoder, TimeSpan.FromMilliseconds(300));
        await controller.StartAsync(Guid.NewGuid(), "demo-input", cancellationToken: TestContext.Current.CancellationToken);
        await UntilAsync(() => encoder.Session.Peaks.Length > 0 && encoder.Session.Peaks[^1] > 0.19f);
        var before = encoder.Session.Frames;
        var stopping = new List<BroadcastState>();
        controller.Changed += (_, e) => stopping.Add(e.Snapshot.State);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await controller.StopAsync(TestContext.Current.CancellationToken);
        Assert.InRange(watch.Elapsed, TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(2));
        Assert.Equal(BroadcastState.Stopping, stopping[0]);
        Assert.Equal(1, encoder.Session.Disposals);
        var fade = encoder.Session.Peaks[before..];
        Assert.True(fade.Length > 2);
        Assert.True(fade[^1] < 0.02f, $"last frame peak {fade[^1]}");
        Assert.True(fade[0] > fade[^1]);
    }

    [Fact]
    public async Task Cancelled_stop_skips_the_fade()
    {
        await using var capture = new AudioCaptureService(new ToneAudioCaptureProvider(), NullLogger<AudioCaptureService>.Instance);
        var encoder = new MemoryEncoder();
        using var controller = Create(capture, encoder, TimeSpan.FromSeconds(30));
        await controller.StartAsync(Guid.NewGuid(), "demo-input", cancellationToken: TestContext.Current.CancellationToken);
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Live);
        using var forced = new CancellationTokenSource();
        var stop = controller.StopAsync(forced.Token);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        forced.Cancel();
        await stop.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(BroadcastState.Idle, controller.Snapshot.State);
        Assert.False(capture.Snapshot.IsCapturing);
    }

    private static void AssertFadesIn(float[] peaks)
    {
        Assert.True(peaks[0] < 0.05f, $"first frame peak {peaks[0]}");
        Assert.True(peaks[^1] > peaks[0]);
    }

    internal static BroadcastController Create(AudioCaptureService capture, IBroadcastEncoder encoder, TimeSpan? fade = null)
        => new(capture, new FixedTargets(), encoder, NullLogger<BroadcastController>.Instance)
        {
            FadeLength = fade ?? BroadcastController.DefaultFadeLength,
        };

    internal static async Task UntilAsync(Func<bool> condition)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        while (!condition())
        {
            await Task.Delay(20, deadline.Token);
        }
    }

    internal sealed class RetryingEncoder : IBroadcastEncoder
    {
        internal List<(BroadcastTarget Target, EncoderOptions Options)> Requests { get; } = [];
        internal int Starts { get; private set; }
        internal MemoryEncoderSession Session { get; private set; } = new();
        internal Func<int, IOException?>? StartError { get; init; }
        internal bool BlockRetry { get; init; }

        public async Task<IEncoderSession> StartAsync(BroadcastTarget target, EncoderOptions? options = null, CancellationToken cancellationToken = default)
        {
            Starts++;
            Requests.Add((target, options!));
            if (BlockRetry && Starts > 1)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            if (StartError?.Invoke(Starts) is { } error)
            {
                throw error;
            }
            Session = new();
            return Session;
        }
    }

    private sealed class WaitingTargets : IBroadcastTargetProvider
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<BroadcastTarget> GetAsync(Guid profileId, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException();
        }
    }
}

/// <summary>A station target whose password can be renewed, like the account's stations.</summary>
internal sealed class RenewingTargets : IBroadcastTargetProvider
{
    internal int Renewals { get; private set; }

    public Task<BroadcastTarget> GetAsync(Guid profileId, CancellationToken cancellationToken = default)
        => Task.FromResult(new BroadcastTarget(new(profileId, "Station", "127.0.0.1", 8000, "/test.mp3"), "stored"));

    public Task<BroadcastTarget?> RenewAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        Renewals++;
        return Task.FromResult<BroadcastTarget?>(new BroadcastTarget(new(profileId, "Station", "127.0.0.1", 8000, "/test.mp3"),
            $"renewed-{Renewals}"));
    }
}

internal sealed class FixedTargets(ConnectionProfile? profile = null, string password = "test-only") : IBroadcastTargetProvider
{
    public Task<BroadcastTarget> GetAsync(Guid profileId, CancellationToken cancellationToken = default)
        => Task.FromResult(new BroadcastTarget(profile ?? new(profileId, "Station", "127.0.0.1", 8000, "/test.mp3"), password));
}

internal sealed class MemoryEncoder : IBroadcastEncoder
{
    internal MemoryEncoderSession Session { get; private set; } = new();
    internal bool RejectFrames { get; init; }
    public Task<IEncoderSession> StartAsync(BroadcastTarget target, EncoderOptions? options = null, CancellationToken cancellationToken = default)
    {
        Session = new() { RejectFrames = RejectFrames };
        return Task.FromResult<IEncoderSession>(Session);
    }
}

internal sealed class MemoryEncoderSession : IEncoderSession
{
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private EncoderSnapshot _snapshot = new(EncoderState.Starting, "Starting", 0);
    internal bool RejectFrames { get; init; }
    private readonly List<float> _peaks = [];
    internal int Frames { get; private set; }
    /// <summary>Peak level of each submitted frame, in order.</summary>
    internal float[] Peaks
    {
        get
        {
            lock (_peaks)
            {
                return [.. _peaks];
            }
        }
    }
    internal int Disposals { get; private set; }
    internal AudioFormat? LastFormat { get; private set; }
    public EncoderSnapshot Snapshot => Volatile.Read(ref _snapshot);
    public Task Completion => _completion.Task;
    public void Submit(PcmFrame frame)
    {
        if (Completion.IsCompleted)
        {
            throw new IOException(Snapshot.Message);
        }
        if (RejectFrames)
        {
            throw new EncoderException("Encoder queue overrun.");
        }
        Frames++;
        LastFormat = frame.Format;
        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(frame.Data.Span);
        var peak = 0f;
        foreach (var sample in samples)
        {
            peak = Math.Max(peak, Math.Abs(sample));
        }
        lock (_peaks)
        {
            _peaks.Add(peak);
        }
        Volatile.Write(ref _snapshot, new(EncoderState.Streaming, "Live", frame.Data.Length));
    }
    internal void Fail(IOException? error = null)
    {
        error ??= new IOException("Connection lost.");
        Volatile.Write(ref _snapshot, new(EncoderState.Failed, error.Message, 0));
        _completion.TrySetException(error);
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
