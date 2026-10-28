using Tropicast.Station.Infrastructure;

namespace Tropicast.Station.Encoding;

/// <summary>Where an <see cref="FfmpegSession"/> sends the encoded audio: a Tropicast mount or a recording file.</summary>
internal interface IEncodedSink : IAsyncDisposable
{
    /// <summary>The failure shown when a write takes more than 10 seconds.</summary>
    string StalledMessage { get; }
    /// <summary>The failure shown when the sink cannot be closed cleanly.</summary>
    string ReleaseFailedMessage { get; }
    ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);
    /// <summary>Completes only by failing (the sink was closed from the other end) or on cancellation.</summary>
    Task MonitorAsync(CancellationToken cancellationToken);
}

/// <summary>A Tropicast source connection: the server may close it or reject the stream.</summary>
internal sealed class SourceSink(TropicastSourceConnection connection) : IEncodedSink
{
    public string StalledMessage => "Tropicast stopped accepting audio for 10 seconds. Publishing stopped.";
    public string ReleaseFailedMessage => "The Tropicast connection could not be released cleanly. Restart the app before retrying.";
    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        => connection.AudioStream.WriteAsync(data, cancellationToken);
    public Task MonitorAsync(CancellationToken cancellationToken) => connection.MonitorAsync(cancellationToken);
    public ValueTask DisposeAsync() => connection.DisposeAsync();
}

/// <summary>
/// A recording file. Each write is flushed to the operating system, so a crash loses at most the audio FFmpeg still
/// held: MP3 and Ogg are made of independent frames and pages, and the file up to there stays playable.
/// </summary>
internal sealed class FileSink(FileStream file) : IEncodedSink
{
    private bool _writeFailed;

    internal const string WriteFailedMessage
        = "Recording stopped: the recording could not be written (disk full or folder not writable). The broadcast continues.";

    public string StalledMessage => "Recording stopped: the disk did not accept audio for 10 seconds. The broadcast continues.";
    public string ReleaseFailedMessage => "Recording stopped: the end of the recording could not be saved. The broadcast continues.";

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        try
        {
            await file.WriteAsync(data, cancellationToken).ConfigureAwait(false);
            await file.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _writeFailed = true;
            // Not transient: a full disk does not come back by itself, and the path may name the user.
            throw new EncoderException(WriteFailedMessage);
        }
    }

    public Task MonitorAsync(CancellationToken cancellationToken) => Task.Delay(Timeout.Infinite, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        try
        {
            await file.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // After a failed write, closing fails the same way: the write failure is the one to report.
            if (!_writeFailed)
            {
                throw new IOException(ReleaseFailedMessage);
            }
        }
    }
}
