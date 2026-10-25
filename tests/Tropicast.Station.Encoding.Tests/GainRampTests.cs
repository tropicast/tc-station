using System.Runtime.InteropServices;
using Tropicast.Station.Audio;

namespace Tropicast.Station.Encoding.Tests;

public sealed class GainRampTests
{
    private static readonly AudioFormat Stereo = new(48000, 2);

    [Fact]
    public void Starts_silent_and_reaches_full_level_after_its_length()
    {
        var ramp = new GainRamp(Stereo, TimeSpan.FromMilliseconds(100));
        var first = Samples(ramp.Apply(Ones(480)));
        Assert.Equal(0f, first[0]);
        Assert.Equal(0f, first[1]);
        Assert.True(first[^1] is > 0.09f and < 0.11f);
        Assert.True(IsRising(first));
        for (var i = 0; i < 9; i++)
        {
            ramp.Apply(Ones(480));
        }
        Assert.Equal(1, ramp.Gain);
        var steady = Ones(480);
        Assert.Same(steady, ramp.Apply(steady));
    }

    [Fact]
    public async Task Fade_out_reaches_silence_after_its_length_and_completes()
    {
        var ramp = new GainRamp(Stereo, TimeSpan.FromMilliseconds(100));
        for (var i = 0; i < 10; i++)
        {
            ramp.Apply(Ones(480));
        }
        var fade = ramp.FadeOutAsync();
        for (var i = 0; i < 9; i++)
        {
            ramp.Apply(Ones(480));
            Assert.False(fade.IsCompleted);
        }
        var last = Samples(ramp.Apply(Ones(480)));
        await fade.WaitAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        Assert.Equal(0, ramp.Gain);
        Assert.True(last[^1] < 0.01f);
        Assert.All(Samples(ramp.Apply(Ones(480))), sample => Assert.Equal(0f, sample));
    }

    [Fact]
    public async Task Fade_out_during_fade_in_starts_from_the_current_level()
    {
        var ramp = new GainRamp(Stereo, TimeSpan.FromMilliseconds(100));
        ramp.Apply(Ones(2400));
        Assert.InRange(ramp.Gain, 0.49, 0.51);
        var fade = ramp.FadeOutAsync();
        var down = Samples(ramp.Apply(Ones(2400)));
        await fade.WaitAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        Assert.InRange(down[0], 0.49f, 0.51f);
        Assert.True(IsFalling(down));
    }

    [Fact]
    public async Task Fade_out_before_any_audio_completes_at_once()
    {
        var ramp = new GainRamp(Stereo, TimeSpan.FromSeconds(1));
        var fade = ramp.FadeOutAsync();
        Assert.True(fade.IsCompletedSuccessfully);
        await fade;
        Assert.Equal(0, ramp.Gain);
    }

    [Fact]
    public void A_new_ramp_for_a_reconnect_starts_silent_again()
    {
        var before = new GainRamp(Stereo, TimeSpan.FromMilliseconds(10));
        before.Apply(Ones(4800));
        Assert.Equal(1, before.Gain);
        var after = new GainRamp(Stereo, TimeSpan.FromMilliseconds(10));
        Assert.Equal(0f, Samples(after.Apply(Ones(480)))[0]);
    }

    [Fact]
    public void Leaves_the_input_frame_untouched()
    {
        var ramp = new GainRamp(Stereo, TimeSpan.FromMilliseconds(100));
        var input = Ones(480);
        ramp.Apply(input);
        Assert.All(Samples(input), sample => Assert.Equal(1f, sample));
    }

    private static PcmFrame Ones(int frames)
    {
        var samples = new float[frames * Stereo.Channels];
        Array.Fill(samples, 1f);
        return new PcmFrame(Stereo, MemoryMarshal.AsBytes(samples.AsSpan()).ToArray());
    }

    private static float[] Samples(PcmFrame frame) => MemoryMarshal.Cast<byte, float>(frame.Data.Span).ToArray();

    private static bool IsRising(float[] samples) => samples.Zip(samples.Skip(1)).All(pair => pair.Second >= pair.First);

    private static bool IsFalling(float[] samples) => samples.Zip(samples.Skip(1)).All(pair => pair.Second <= pair.First);
}
