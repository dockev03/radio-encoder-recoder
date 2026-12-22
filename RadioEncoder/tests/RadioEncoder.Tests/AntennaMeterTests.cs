using RadioEncoder.Core.Metering;
using Xunit;

namespace RadioEncoder.Tests;

public class AntennaMeterTests
{
    private readonly AntennaMeter _meter = new();

    // --- Loudness : signaux 1 à 5 d'EBU Tech 3341, tolérance ±0,1 LU ---

    [Theory]
    [InlineData(-23)]
    [InlineData(-33)]
    public void Loudness_OfSteadyTone(double level)
    {
        Feed(Signal.Sine(20, level));
        Assert.Equal(level, _meter.Status.Momentary!.Value, 0.1);
        Assert.Equal(level, _meter.Status.ShortTerm!.Value, 0.1);
        Assert.Equal(level, _meter.Status.Integrated!.Value, 0.1);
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

        Assert.Equal(-23, _meter.Status.Integrated!.Value, 0.1);
    }

    [Fact]
    public void Loudness_IsUnknown_WithoutEnoughSound()
    {
        Feed(Signal.Sine(0.38, -23));
        Assert.Null(_meter.Status.Momentary);
        Feed(Signal.Sine(0.02, -23));
        Assert.NotNull(_meter.Status.Momentary);
        Assert.Null(_meter.Status.ShortTerm);

        var silent = new AntennaMeter();
        Feed(silent, Signal.Sine(5, 0, 0));
        Assert.Null(silent.Status.Momentary);
        Assert.Null(silent.Status.Integrated);
    }

    [Fact]
    public void ResetIntegrated_ForgetsEarlierSound()
    {
        // Pas un multiple de 100 ms : le bloc entamé ne doit pas compter non plus.
        Feed(Signal.Sine(5.06, -10));
        _meter.ResetIntegrated();
        Assert.Null(_meter.Status.Integrated);
        Feed(Signal.Sine(5, -30));
        Assert.Equal(-30, _meter.Status.Integrated!.Value, 0.1);
    }

    [Fact]
    public void Interrupt_ClearsEverything_ExceptIntegratedLoudness()
    {
        Feed(Signal.Sine(5, -20));
        var integrated = _meter.Status.Integrated;
        Assert.NotNull(integrated);

        _meter.Interrupt();
        Assert.Equal(new LoudnessStatus(Integrated: integrated), _meter.Status);
    }

    private void Feed(IEnumerable<byte[]> chunks) => Feed(_meter, chunks);

    private static void Feed(AntennaMeter meter, IEnumerable<byte[]> chunks)
    {
        foreach (var chunk in chunks)
        {
            meter.Process(chunk);
        }
    }
}
