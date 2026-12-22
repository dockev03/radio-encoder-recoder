using RadioEncoder.Core.Audio;
using Xunit;

namespace RadioEncoder.Tests;

public class AudioHubTests
{
    [Fact]
    public void SlowSubscriber_LosesOldestChunks_WithoutAffectingOthers()
    {
        var hub = new AudioHub();
        using var slow = hub.Subscribe(2);
        using var fast = hub.Subscribe(10);

        for (byte i = 1; i <= 4; i++)
        {
            hub.Publish(new[] { i });
        }

        Assert.Equal([3, 4], ReadAll(slow));
        Assert.Equal([1, 2, 3, 4], ReadAll(fast));
    }

    [Fact]
    public void Drain_DropsPendingAudio()
    {
        var hub = new AudioHub();
        using var subscription = hub.Subscribe(10);
        hub.Publish(new byte[] { 1 });
        subscription.Drain();
        hub.Publish(new byte[] { 2 });
        Assert.Equal([2], ReadAll(subscription));
    }

    [Fact]
    public void DisposedSubscription_ReceivesNothing()
    {
        var hub = new AudioHub();
        var subscription = hub.Subscribe(10);
        subscription.Dispose();
        hub.Publish(new byte[] { 1 });
        Assert.Empty(ReadAll(subscription));
    }

    private static List<byte> ReadAll(AudioHub.Subscription subscription)
    {
        var values = new List<byte>();
        while (subscription.Reader.TryRead(out var chunk))
        {
            values.Add(chunk.Span[0]);
        }

        return values;
    }
}
