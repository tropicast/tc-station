using Microsoft.Extensions.Logging.Abstractions;
using Tropicast.Station.Audio;
using static Tropicast.Station.Encoding.Tests.BroadcastControllerTests;

namespace Tropicast.Station.Encoding.Tests;

/// <summary>Recording a broadcast to a local file (#100).</summary>
public sealed class RecordingTests
{
    [Fact]
    public async Task Recording_starts_once_live_follows_the_capture_and_is_saved_on_stop()
    {
        var folder = TempFolder();
        await using var capture = new AudioCaptureService(new ToneAudioCaptureProvider(), NullLogger<AudioCaptureService>.Instance);
        var recorder = new MemoryRecorder();
        using var controller = Create(capture, new MemoryEncoder(), recorder);
        await controller.StartAsync(Guid.NewGuid(), "demo-input", recordingFolder: folder,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotEqual(RecordingState.Recording, controller.Snapshot.Recording?.State);
        await UntilAsync(() => controller.Snapshot.Recording?.State == RecordingState.Recording);
        Assert.Equal(BroadcastState.Live, controller.Snapshot.State);
        var path = Assert.Single(recorder.Paths);
        Assert.Equal(folder, Path.GetDirectoryName(path));
        Assert.EndsWith(".mp3", path, StringComparison.Ordinal);
        Assert.StartsWith("Station-", Path.GetFileName(path), StringComparison.Ordinal);
        Assert.Equal(128, recorder.Options!.BitrateKbps);
        await UntilAsync(() => recorder.Session.Frames > 0 && controller.Snapshot.Recording!.Bytes > 0);
        await controller.StopAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, recorder.Session.Disposals);
        var recording = controller.Snapshot.Recording!;
        Assert.Equal(RecordingState.Saved, recording.State);
        Assert.Equal(path, recording.Path);
        Assert.Contains(Path.GetFileName(path), recording.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_folder_means_no_recording()
    {
        await using var capture = new AudioCaptureService(new ToneAudioCaptureProvider(), NullLogger<AudioCaptureService>.Instance);
        var recorder = new MemoryRecorder();
        using var controller = Create(capture, new MemoryEncoder(), recorder);
        await controller.StartAsync(Guid.NewGuid(), "demo-input", cancellationToken: TestContext.Current.CancellationToken);
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Live);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        await controller.StopAsync(TestContext.Current.CancellationToken);
        Assert.Empty(recorder.Paths);
        Assert.Null(controller.Snapshot.Recording);
    }

    [Fact]
    public async Task A_recording_that_cannot_start_leaves_the_broadcast_live()
    {
        await using var capture = new AudioCaptureService(new ToneAudioCaptureProvider(), NullLogger<AudioCaptureService>.Instance);
        var recorder = new MemoryRecorder { StartError = new EncoderException(FfmpegBroadcastRecorder.FolderNotWritableMessage) };
        using var controller = Create(capture, new MemoryEncoder(), recorder);
        await controller.StartAsync(Guid.NewGuid(), "demo-input", recordingFolder: TempFolder(),
            cancellationToken: TestContext.Current.CancellationToken);
        await UntilAsync(() => controller.Snapshot.Recording?.State == RecordingState.Failed);
        Assert.Equal(BroadcastState.Live, controller.Snapshot.State);
        Assert.Contains("not writable", controller.Snapshot.Recording!.Message, StringComparison.Ordinal);
        await controller.StopAsync(TestContext.Current.CancellationToken);
        Assert.Equal(BroadcastState.Idle, controller.Snapshot.State);
        Assert.Equal(RecordingState.Failed, controller.Snapshot.Recording!.State);
    }

    [Fact]
    public async Task A_write_failure_ends_only_the_recording()
    {
        await using var capture = new AudioCaptureService(new ToneAudioCaptureProvider(), NullLogger<AudioCaptureService>.Instance);
        var encoder = new MemoryEncoder();
        var recorder = new MemoryRecorder();
        using var controller = Create(capture, encoder, recorder);
        await controller.StartAsync(Guid.NewGuid(), "demo-input", recordingFolder: TempFolder(),
            cancellationToken: TestContext.Current.CancellationToken);
        await UntilAsync(() => controller.Snapshot.Recording?.State == RecordingState.Recording);
        recorder.Session.Fail(new EncoderException(FileSink.WriteFailedMessage));
        await UntilAsync(() => controller.Snapshot.Recording?.State == RecordingState.Failed);
        var recording = controller.Snapshot.Recording!;
        Assert.Contains("disk full", recording.Message, StringComparison.Ordinal);
        Assert.Contains(Path.GetFileName(recording.Path!), recording.Message, StringComparison.Ordinal);
        Assert.Equal(BroadcastState.Live, controller.Snapshot.State);
        var frames = encoder.Session.Frames;
        await UntilAsync(() => encoder.Session.Frames > frames);
        Assert.Equal(1, recorder.Session.Disposals);
        await controller.StopAsync(TestContext.Current.CancellationToken);
        Assert.Equal(RecordingState.Failed, controller.Snapshot.Recording!.State);
    }

    [Fact]
    public async Task Native_encoder_failures_are_not_shown_in_the_recording_message()
    {
        await using var capture = new AudioCaptureService(new ToneAudioCaptureProvider(), NullLogger<AudioCaptureService>.Instance);
        var recorder = new MemoryRecorder();
        using var controller = Create(capture, new MemoryEncoder(), recorder);
        await controller.StartAsync(Guid.NewGuid(), "demo-input", recordingFolder: TempFolder(),
            cancellationToken: TestContext.Current.CancellationToken);
        await UntilAsync(() => controller.Snapshot.Recording?.State == RecordingState.Recording);
        recorder.Session.Fail(new IOException("native text /home/someone/secret"));
        await UntilAsync(() => controller.Snapshot.Recording?.State == RecordingState.Failed);
        Assert.DoesNotContain("someone", controller.Snapshot.Recording!.Message, StringComparison.Ordinal);
        Assert.Contains("recording encoder failed", controller.Snapshot.Recording!.Message, StringComparison.Ordinal);
        await controller.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task The_recording_keeps_the_audio_captured_while_the_stream_reconnects()
    {
        await using var capture = new AudioCaptureService(new ToneAudioCaptureProvider(), NullLogger<AudioCaptureService>.Instance);
        var encoder = new RetryingEncoder();
        var recorder = new MemoryRecorder();
        using var controller = new BroadcastController(capture, new FixedTargets(), encoder,
            NullLogger<BroadcastController>.Instance, recorder);
        await controller.StartAsync(Guid.NewGuid(), "demo-input", recordingFolder: TempFolder(),
            cancellationToken: TestContext.Current.CancellationToken);
        await UntilAsync(() => controller.Snapshot.Recording?.State == RecordingState.Recording);
        encoder.Session.Fail();
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Reconnecting);
        var frames = recorder.Session.Frames;
        await UntilAsync(() => recorder.Session.Frames > frames + 5);
        Assert.Equal(BroadcastState.Reconnecting, controller.Snapshot.State);
        Assert.Equal(RecordingState.Recording, controller.Snapshot.Recording!.State);
        await controller.RetryNowAsync(TestContext.Current.CancellationToken);
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Live);
        await controller.StopAsync(TestContext.Current.CancellationToken);
        // One file for the whole broadcast.
        Assert.Single(recorder.Paths);
        Assert.Equal(RecordingState.Saved, controller.Snapshot.Recording!.State);
    }

    [Fact]
    public async Task A_broadcast_that_never_goes_live_records_nothing()
    {
        await using var capture = new AudioCaptureService(new ToneAudioCaptureProvider(), NullLogger<AudioCaptureService>.Instance);
        var encoder = new RetryingEncoder { StartError = _ => new IOException("Unreachable.") };
        var recorder = new MemoryRecorder();
        using var controller = new BroadcastController(capture, new FixedTargets(), encoder,
            NullLogger<BroadcastController>.Instance, recorder);
        await controller.StartAsync(Guid.NewGuid(), "demo-input", recordingFolder: TempFolder(),
            cancellationToken: TestContext.Current.CancellationToken);
        await UntilAsync(() => controller.Snapshot.State == BroadcastState.Reconnecting);
        Assert.Equal(RecordingState.Waiting, controller.Snapshot.Recording!.State);
        await controller.StopAsync(TestContext.Current.CancellationToken);
        Assert.Empty(recorder.Paths);
        Assert.Equal(RecordingState.Off, controller.Snapshot.Recording!.State);
    }

    [Fact]
    public async Task Stop_fades_the_recording_out_like_the_stream()
    {
        await using var capture = new AudioCaptureService(new ToneAudioCaptureProvider(), NullLogger<AudioCaptureService>.Instance);
        var recorder = new MemoryRecorder();
        using var controller = Create(capture, new MemoryEncoder(), recorder, TimeSpan.FromMilliseconds(200));
        await controller.StartAsync(Guid.NewGuid(), "demo-input", recordingFolder: TempFolder(),
            cancellationToken: TestContext.Current.CancellationToken);
        await UntilAsync(() => recorder.Session.Peaks.Length > 30);
        await controller.StopAsync(TestContext.Current.CancellationToken);
        var peaks = recorder.Session.Peaks;
        Assert.True(peaks[^1] < 0.01f, $"Last recorded frame peak {peaks[^1]}");
        Assert.Contains(peaks, peak => peak > 0.1f);
    }

    [Theory]
    [InlineData("Radio Soa", "Radio Soa")]
    [InlineData("a/b\\c:d*e?f\"g<h>i|j", "a-b-c-d-e-f-g-h-i-j")]
    [InlineData("  ..  ", "Broadcast")]
    [InlineData(null, "Broadcast")]
    [InlineData("Tab\tname", "Tab-name")]
    public void Station_names_become_portable_file_names(string? station, string expected)
        => Assert.Equal(expected, RecordingFiles.SafeName(station));

    [Fact]
    public void File_names_carry_the_start_time_and_never_replace_a_recording()
    {
        var folder = TempFolder();
        Directory.CreateDirectory(folder);
        var start = new DateTime(2026, 10, 28, 19, 30, 5, DateTimeKind.Local);
        var first = RecordingFiles.PathFor(folder, "Radio Soa", start, EncoderCodec.Mp3);
        Assert.Equal(Path.Combine(folder, "Radio Soa-2026-10-28T19-30.mp3"), first);
        File.WriteAllBytes(first, [1]);
        Assert.Equal(Path.Combine(folder, "Radio Soa-2026-10-28T19-30 (2).mp3"), RecordingFiles.PathFor(folder, "Radio Soa", start, EncoderCodec.Mp3));
        Assert.Equal(Path.Combine(folder, "Radio Soa-2026-10-28T19-30.opus"), RecordingFiles.PathFor(folder, "Radio Soa", start, EncoderCodec.Opus));
        Assert.True(RecordingFiles.SafeName(new string('x', 100)).Length <= 60);
        Assert.EndsWith("Tropicast Station", RecordingFiles.DefaultFolder, StringComparison.Ordinal);
        Directory.Delete(folder, recursive: true);
    }

    [Theory]
    [InlineData(EncoderCodec.Mp3)]
    [InlineData(EncoderCodec.Opus)]
    public async Task FFmpeg_recording_is_a_playable_file_after_stop(EncoderCodec codec)
    {
        EncoderTests.RequireBundle();
        var folder = TempFolder();
        try
        {
            var recorder = new FfmpegBroadcastRecorder(NullLogger<FfmpegBroadcastRecorder>.Instance);
            var path = Path.Combine(folder, "nested", "show" + RecordingFiles.Extension(codec));
            var session = await recorder.StartAsync(path, new EncoderOptions(new(48000, 2), codec == EncoderCodec.Opus ? 64 : 128, codec),
                TestContext.Current.CancellationToken);
            await EncoderTests.FeedToneAsync(session, 2);
            await session.DisposeAsync();
            Assert.Equal(EncoderState.Stopped, session.Snapshot.State);
            var audio = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
            Assert.Equal(session.Snapshot.EncodedBytes, audio.Length);
            await EncoderTests.AssertDecodableAsync(audio, 1.5, container: codec == EncoderCodec.Opus ? "ogg" : "mp3");
            await Assert.ThrowsAnyAsync<IOException>(() => recorder.StartAsync(path, new(), TestContext.Current.CancellationToken));
            Assert.Equal(audio.Length, new FileInfo(path).Length);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task FFmpeg_recording_cut_short_by_a_crash_stays_playable()
    {
        EncoderTests.RequireBundle();
        var folder = TempFolder();
        try
        {
            var path = Path.Combine(folder, "crash.mp3");
            var session = await new FfmpegBroadcastRecorder(NullLogger<FfmpegBroadcastRecorder>.Instance)
                .StartAsync(path, new(new(48000, 2)), TestContext.Current.CancellationToken);
            await EncoderTests.FeedToneAsync(session, 2);
            await UntilAsync(() => session.Snapshot.EncodedBytes > 16_000);
            // What a crash leaves: the bytes already written, without FFmpeg's final flush.
            var audio = await ReadSharedAsync(path);
            Assert.NotEmpty(audio);
            await EncoderTests.AssertDecodableAsync(audio, 0.5);
            await session.DisposeAsync();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task FFmpeg_recorder_reports_a_folder_it_cannot_write()
    {
        var file = Path.Combine(Path.GetTempPath(), $"tc-not-a-folder-{Guid.NewGuid():N}");
        await File.WriteAllBytesAsync(file, [1], TestContext.Current.CancellationToken);
        try
        {
            var recorder = new FfmpegBroadcastRecorder(NullLogger<FfmpegBroadcastRecorder>.Instance);
            // A file where the folder should be: the folder cannot be created, as on a read-only drive.
            var error = await Assert.ThrowsAnyAsync<IOException>(() => recorder.StartAsync(Path.Combine(file, "show.mp3"), new(),
                TestContext.Current.CancellationToken));
            Assert.Equal(FfmpegBroadcastRecorder.FolderNotWritableMessage, error.Message);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task File_sink_turns_a_full_disk_into_a_recording_message()
    {
        // Linux's /dev/full fails every write with "no space left on device".
        if (!File.Exists("/dev/full"))
        {
            Assert.Skip("Needs /dev/full (Linux).");
        }
        await using var sink = new FileSink(new FileStream("/dev/full", FileMode.Open, FileAccess.Write));
        var error = await Assert.ThrowsAsync<EncoderException>(() =>
            sink.WriteAsync(new byte[] { 1, 2, 3 }, TestContext.Current.CancellationToken).AsTask());
        Assert.Equal(FileSink.WriteFailedMessage, error.Message);
        Assert.False(BroadcastController.CanRetry(error));
        using var cancel = new CancellationTokenSource();
        var monitor = sink.MonitorAsync(cancel.Token);
        Assert.False(monitor.IsCompleted);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => monitor);
    }

    private static BroadcastController Create(AudioCaptureService capture, IBroadcastEncoder encoder, IBroadcastRecorder recorder,
        TimeSpan? fade = null)
        => new(capture, new FixedTargets(), encoder, NullLogger<BroadcastController>.Instance, recorder)
        {
            FadeLength = fade ?? BroadcastController.DefaultFadeLength,
        };

    private static string TempFolder() => Path.Combine(Path.GetTempPath(), $"tc-recordings-{Guid.NewGuid():N}");

    private static async Task<byte[]> ReadSharedAsync(string path)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var copy = new MemoryStream();
        await file.CopyToAsync(copy, TestContext.Current.CancellationToken);
        return copy.ToArray();
    }

    private sealed class MemoryRecorder : IBroadcastRecorder
    {
        internal List<string> Paths { get; } = [];
        internal EncoderOptions? Options { get; private set; }
        internal MemoryEncoderSession Session { get; private set; } = new();
        internal IOException? StartError { get; init; }

        public Task<IEncoderSession> StartAsync(string path, EncoderOptions options, CancellationToken cancellationToken = default)
        {
            if (StartError is not null)
            {
                throw StartError;
            }
            Paths.Add(path);
            Options = options;
            Session = new();
            return Task.FromResult<IEncoderSession>(Session);
        }
    }
}
