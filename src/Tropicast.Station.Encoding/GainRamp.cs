using System.Runtime.InteropServices;
using Tropicast.Station.Audio;

namespace Tropicast.Station.Encoding;

/// <summary>
/// Linear gain on float32 PCM for one publisher session: fades in from silence as soon as audio flows, and out to
/// silence on request. Frames arrive on the capture thread; <see cref="FadeOutAsync"/> is called from the stop path.
/// </summary>
internal sealed class GainRamp
{
    private readonly object _sync = new();
    private readonly TaskCompletionSource _silent = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly double _perFrame;
    private double _gain;
    private double _step;

    internal GainRamp(AudioFormat format, TimeSpan length)
    {
        ArgumentNullException.ThrowIfNull(format);
        if (format.Encoding != PcmEncoding.Float32)
        {
            throw new ArgumentException("The gain ramp needs float32 PCM.", nameof(format));
        }
        _perFrame = 1.0 / Math.Max(1, format.SampleRate * length.TotalSeconds);
        _step = _perFrame;
    }

    internal double Gain
    {
        get
        {
            lock (_sync)
            {
                return _gain;
            }
        }
    }

    /// <summary>The frame with the ramp applied; the frame itself once the fade-in is over.</summary>
    internal PcmFrame Apply(PcmFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        lock (_sync)
        {
            if (_step == 0 && _gain >= 1)
            {
                return frame;
            }
            var data = frame.Data.ToArray();
            var samples = MemoryMarshal.Cast<byte, float>(data.AsSpan());
            var channels = frame.Format.Channels;
            for (var index = 0; index < samples.Length; index += channels)
            {
                for (var channel = 0; channel < channels; channel++)
                {
                    samples[index + channel] *= (float)_gain;
                }
                _gain = Math.Clamp(_gain + _step, 0, 1);
            }
            if (_step > 0 && _gain >= 1)
            {
                _step = 0;
            }
            else if (_step < 0 && _gain <= 0)
            {
                _step = 0;
                _silent.TrySetResult();
            }
            return new PcmFrame(frame.Format, data);
        }
    }

    /// <summary>Starts the fade-out from the current gain; completes once a frame has reached silence.</summary>
    internal Task FadeOutAsync()
    {
        lock (_sync)
        {
            if (_gain <= 0)
            {
                _step = 0;
                _silent.TrySetResult();
            }
            else if (!_silent.Task.IsCompleted)
            {
                _step = -_perFrame;
            }
            return _silent.Task;
        }
    }
}
