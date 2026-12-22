using RadioEncoder.Core.Metering;
using Xunit;

namespace RadioEncoder.Tests;

public class AudioMeterTests
{
    private readonly AudioMeter _meter = new(new MeterOptions());

    // --- Loudness : signaux 1 à 5 d'EBU Tech 3341, tolérance ±0,1 LU ---

    [Theory]
    [InlineData(-23)]
    [InlineData(-33)]
    public void Loudness_OfSteadyTone(double level)
    {
        Feed(Signal.Sine(20, level));
        Assert.Equal(level, _meter.Status.MomentaryLufs!.Value, 0.1);
        Assert.Equal(level, _meter.Status.ShortTermLufs!.Value, 0.1);
        Assert.Equal(level, _meter.Status.IntegratedLufs!.Value, 0.1);
    }

    [Theory]
    [InlineData(new double[] { 10, -36, 60, -23, 10, -36 })]
    [InlineData(new double[] { 10, -72, 10, -36, 60, -23, 10, -36, 10, -72 })]
    [InlineData(new double[] { 20, -26, 20.1, -20, 20, -26 })]
    public void IntegratedLoudness_IgnoresQuietPassages(double[] durationsAndLevels)
    {
        foreach (var part in durationsAndLevels.Chunk(2))
        {
            Feed(Signal.Sine(part[0], part[1]));
        }

        Assert.Equal(-23, _meter.Status.IntegratedLufs!.Value, 0.1);
    }

    [Fact]
    public void Loudness_IsUnknown_WithoutEnoughSound()
    {
        Feed(Signal.Sine(0.38, -23));
        Assert.Null(_meter.Status.MomentaryLufs);
        Feed(Signal.Sine(0.02, -23));
        Assert.NotNull(_meter.Status.MomentaryLufs);
        Assert.Null(_meter.Status.ShortTermLufs);

        var silent = new AudioMeter(new MeterOptions());
        Feed(silent, Signal.Sine(5, 0, 0));
        Assert.Null(silent.Status.MomentaryLufs);
        Assert.Null(silent.Status.IntegratedLufs);
    }

    [Fact]
    public void ResetIntegrated_ForgetsEarlierSound()
    {
        // Pas un multiple de 100 ms : le bloc entamé ne doit pas compter non plus.
        Feed(Signal.Sine(5.06, -10));
        _meter.ResetIntegrated();
        Assert.Null(_meter.Status.IntegratedLufs);
        Feed(Signal.Sine(5, -30));
        Assert.Equal(-30, _meter.Status.IntegratedLufs!.Value, 0.1);
    }

    // --- Niveaux, forme d'onde et phase ---

    [Fact]
    public void Levels_ArePerChannel_WithoutDcOffset()
    {
        Feed(Signal.Sine(1, Signal.Amplitude(-12), Signal.Amplitude(-30), offset: 0.1));
        Assert.True(_meter.Status.Receiving);
        Assert.Equal(-12, _meter.Status.LeftDb, 0.1);
        Assert.Equal(-30, _meter.Status.RightDb, 0.1);
    }

    [Fact]
    public void Waveform_KeepsLastSixSeconds()
    {
        Feed(Signal.Sine(6, 0, 0));
        Feed(Signal.Sine(1, 0.5, 0.25));
        var points = _meter.Waveform();
        Assert.Equal(300, points.Length);
        Assert.Equal(0, points[0].Left);
        Assert.Equal(0.5 * 2 / Math.PI, points[^1].Left, 0.001);
        Assert.Equal(0.25 * 2 / Math.PI, points[^1].Right, 0.001);
    }

    [Theory]
    [InlineData(0.5, 0.25, 1, true)]
    [InlineData(0.5, -0.5, -1, false)]
    public void Correlation_ReflectsPhase(double left, double right, double expected, bool mono)
    {
        Feed(Signal.Sine(1, left, right));
        Assert.Equal(expected, _meter.Status.Correlation!.Value, 0.001);
        Assert.Equal(mono, _meter.Status.Mono);
    }

    [Fact]
    public void Correlation_IsNearZero_ForUnrelatedChannels_AndUnknown_WhenOneIsMuted()
    {
        Feed(Signal.Stereo(5, t => (0.5 * Math.Sin(2000 * Math.PI * t), 0.5 * Math.Sin(3000 * Math.PI * t))));
        Assert.Equal(0, _meter.Status.Correlation!.Value, 0.01);
        Assert.False(_meter.Status.Mono);

        var muted = new AudioMeter(new MeterOptions());
        Feed(muted, Signal.Sine(1, 0.5, 0));
        Assert.Null(muted.Status.Correlation);
    }

    // --- Alertes ---

    [Fact]
    public void Silence_IsRaisedAfterDelay_AndClearedBySound()
    {
        Feed(Signal.Sine(9.98, -55));
        Assert.Equal(AudioAlerts.None, _meter.Status.Alerts);
        Feed(Signal.Sine(0.02, -55));
        Assert.Equal(AudioAlerts.Silence, _meter.Status.Alerts);
        Feed(Signal.Sine(0.02, -20));
        Assert.Equal(AudioAlerts.None, _meter.Status.Alerts);
    }

    [Theory]
    [InlineData(0, 0.5, AudioAlerts.LeftLost)]
    [InlineData(0.5, 0, AudioAlerts.RightLost)]
    [InlineData(0.01, 0.002, AudioAlerts.None)] // 14 dB d'écart seulement.
    public void LostChannel_IsIdentified(double left, double right, AudioAlerts expected)
    {
        Feed(Signal.Sine(9.98, left, right));
        Assert.Equal(AudioAlerts.None, _meter.Status.Alerts);
        Feed(Signal.Sine(0.02, left, right));
        Assert.Equal(expected, _meter.Status.Alerts);
        Feed(Signal.Sine(0.02, 0.5, 0.5));
        Assert.Equal(AudioAlerts.None, _meter.Status.Alerts);
    }

    [Fact]
    public void LostChannel_IsDetected_DespitePausesInSpeech()
    {
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(AudioAlerts.None, _meter.Status.Alerts);
            Feed(Signal.Sine(1, 0, 0));
            Feed(Signal.Sine(2, 0.5, 0));
        }

        Assert.Equal(AudioAlerts.RightLost, _meter.Status.Alerts);
    }

    [Fact]
    public void Click_DuringSilence_IsNotALostChannel()
    {
        Feed(Signal.Sine(12, 0, 0));
        Feed(Signal.Sine(0.02, 0.5, 0));
        Assert.Equal(AudioAlerts.None, _meter.Status.Alerts);
    }

    [Fact]
    public void Clipping_IsPerChannel_AndHeld()
    {
        Feed(Signal.Sine(0.02, 1.5, 0.5));
        Assert.Equal(AudioAlerts.LeftClipping, _meter.Status.Alerts);
        Feed(Signal.Sine(4.98, 0.5, 0.5));
        Assert.Equal(AudioAlerts.LeftClipping, _meter.Status.Alerts);
        Feed(Signal.Sine(0.02, 0.5, 0.5));
        Assert.Equal(AudioAlerts.None, _meter.Status.Alerts);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void Clipping_NeedsThreeConsecutiveSamples_EvenAcrossBlocks(int samples, bool expected)
    {
        // Un échantillon à la fin du premier bloc, les autres au début du suivant.
        Feed(Signal.Stereo(0.04, t => (Math.Round(t * 48000) is var n && n >= 959 && n < 959 + samples ? 1 : 0, 0)));
        Assert.Equal(expected, _meter.Status.Alerts.HasFlag(AudioAlerts.LeftClipping));
    }

    [Fact]
    public void Clipping_IsReachable_AtZeroDb()
    {
        var meter = new AudioMeter(new MeterOptions { ClippingDb = 0 });
        Feed(meter, Signal.Stereo(0.02, t => (Math.Sin(2000 * Math.PI * t) > 0 ? 1 : 0, 0)));
        Assert.Equal(AudioAlerts.LeftClipping, meter.Status.Alerts);
    }

    [Fact]
    public void InvertedPhase_IsRaisedAfterDelay()
    {
        Feed(Signal.Sine(4.98, 0.5, -0.5));
        Assert.Equal(AudioAlerts.None, _meter.Status.Alerts);
        Feed(Signal.Sine(0.02, 0.5, -0.5));
        Assert.Equal(AudioAlerts.PhaseInverted, _meter.Status.Alerts);
        Feed(Signal.Sine(3, 0.5, 0.5));
        Assert.Equal(AudioAlerts.None, _meter.Status.Alerts);
    }

    [Fact]
    public void Interrupt_ClearsEverything_ExceptIntegratedLoudness()
    {
        Feed(Signal.Sine(12, 0.5, 0));
        var integrated = _meter.Status.IntegratedLufs;
        Assert.NotNull(integrated);

        _meter.Interrupt();
        Assert.Equal(new MeterStatus { IntegratedLufs = integrated }, _meter.Status);
        Assert.Empty(_meter.Waveform());
    }

    [Fact]
    public void Options_AreValidated()
    {
        Assert.Empty(new MeterOptions().Validate());
        MeterOptions[] mistakes =
        [
            new() { SilenceDb = 0 },
            new() { SilenceDb = double.NaN },
            new() { SilenceSeconds = 0 },
            new() { ChannelGapDb = 0 },
            new() { ChannelLostSeconds = -1 },
            new() { ClippingDb = 1 },
            new() { ClippingHoldSeconds = 0 },
            new() { PhaseCorrelation = 0.5 },
            new() { PhaseSeconds = double.PositiveInfinity },
        ];
        Assert.All(mistakes, options => Assert.Single(options.Validate()));
    }

    private void Feed(IEnumerable<byte[]> chunks) => Feed(_meter, chunks);

    private static void Feed(AudioMeter meter, IEnumerable<byte[]> chunks)
    {
        foreach (var chunk in chunks)
        {
            meter.Process(chunk);
        }
    }
}
