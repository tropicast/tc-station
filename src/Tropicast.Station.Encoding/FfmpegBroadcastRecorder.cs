using Microsoft.Extensions.Logging;

namespace Tropicast.Station.Encoding;

/// <summary>Records a broadcast to a local file, with its own encoder fed from the capture (#100).</summary>
public interface IBroadcastRecorder
{
    /// <summary>Starts encoding to a new file at <paramref name="path"/>; an existing file is never replaced.</summary>
    /// <exception cref="IOException">The file could not be created or the encoder could not start.</exception>
    Task<IEncoderSession> StartAsync(string path, EncoderOptions options, CancellationToken cancellationToken = default);
}

/// <summary>
/// One FFmpeg per recording, independent of the publishers: the file keeps the audio captured while a stream
/// reconnects, and a disk failure ends only the recording, never the broadcast.
/// </summary>
public sealed class FfmpegBroadcastRecorder : IBroadcastRecorder
{
    internal const string FolderNotWritableMessage
        = "Recording could not start: the recordings folder is not writable. Choose another folder in Settings › General. The broadcast continues.";

    private readonly FfmpegExecutable _executable;
    private readonly ILogger<FfmpegBroadcastRecorder> _logger;

    public FfmpegBroadcastRecorder(ILogger<FfmpegBroadcastRecorder> logger) : this(new FfmpegExecutable(), logger) { }
    internal FfmpegBroadcastRecorder(FfmpegExecutable executable, ILogger<FfmpegBroadcastRecorder> logger)
    {
        _executable = executable;
        _logger = logger;
    }

    public async Task<IEncoderSession> StartAsync(string path, EncoderOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        FileStream file;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            file = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read, Options = FileOptions.Asynchronous,
                // Unbuffered: every chunk from FFmpeg goes straight to the operating system.
                BufferSize = 0,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new EncoderException(FolderNotWritableMessage);
        }
        try
        {
            return new FfmpegSession(_executable.Start(options), new FileSink(file), options, _logger);
        }
        catch
        {
            await file.DisposeAsync().ConfigureAwait(false);
            try
            {
                // Nothing was recorded: leave no empty file behind.
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The start failure below is the one to report.
            }
            throw;
        }
    }
}

/// <summary>Where recordings go and how they are named.</summary>
public static class RecordingFiles
{
    private const int MaxNameLength = 60;
    // Windows' reserved characters on every platform, so a recording copied to Windows keeps its name.
    private static readonly char[] Reserved = [.. "<>:\"/\\|?*", .. Path.GetInvalidFileNameChars()];

    /// <summary>The user's Music folder (its platform location), subfolder Tropicast Station.</summary>
    public static string DefaultFolder
    {
        get
        {
            var music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            if (string.IsNullOrEmpty(music))
            {
                music = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Music");
            }
            return Path.Combine(music, "Tropicast Station");
        }
    }

    /// <summary>The file extension for a codec: MP3, or Opus in Ogg.</summary>
    public static string Extension(EncoderCodec codec) => codec == EncoderCodec.Opus ? ".opus" : ".mp3";

    /// <summary>
    /// A new file in <paramref name="folder"/> named after the station and the local start time, for example
    /// <c>Radio Soa-2026-10-28T19-30.mp3</c>; " (2)", " (3)"… is added when that name is taken.
    /// </summary>
    public static string PathFor(string folder, string station, DateTime start, EncoderCodec codec)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        var name = SafeName(station);
        var stem = $"{name}-{start:yyyy'-'MM'-'dd'T'HH'-'mm}";
        var extension = Extension(codec);
        var path = Path.Combine(folder, stem + extension);
        for (var copy = 2; File.Exists(path); copy++)
        {
            path = Path.Combine(folder, $"{stem} ({copy}){extension}");
        }
        return path;
    }

    internal static string SafeName(string? station)
    {
        var chars = (station ?? "").Select(c => char.IsControl(c) || Reserved.Contains(c) ? '-' : c).ToArray();
        var name = new string(chars).Trim().Trim('.').Trim();
        if (name.Length > MaxNameLength)
        {
            name = name[..MaxNameLength].TrimEnd();
        }
        return name.Length == 0 ? "Broadcast" : name;
    }
}
