using System.Threading.Channels;

namespace RadioEncoder.Core.Audio;

/// <summary>
/// Distribue le son capturé à plusieurs consommateurs indépendants.
/// Un consommateur lent perd ses blocs les plus anciens, sans bloquer la capture ni les autres.
/// </summary>
public sealed class AudioHub
{
    private readonly Lock _lock = new();
    private Subscription[] _subscriptions = [];

    public Subscription Subscribe(int capacity)
    {
        var subscription = new Subscription(this, capacity);
        lock (_lock)
        {
            _subscriptions = [.. _subscriptions, subscription];
        }

        return subscription;
    }

    /// <summary>Le bloc est partagé entre les abonnés : il ne doit plus être modifié ensuite.</summary>
    public void Publish(ReadOnlyMemory<byte> chunk)
    {
        Subscription[] subscriptions;
        lock (_lock)
        {
            subscriptions = _subscriptions;
        }

        foreach (var subscription in subscriptions)
        {
            subscription.Write(chunk);
        }
    }

    private void Remove(Subscription subscription)
    {
        lock (_lock)
        {
            _subscriptions = [.. _subscriptions.Where(s => s != subscription)];
        }
    }

    public sealed class Subscription : IDisposable
    {
        private readonly AudioHub _hub;
        private readonly Channel<ReadOnlyMemory<byte>> _channel;
        private long _droppedBytes;

        internal Subscription(AudioHub hub, int capacity)
        {
            _hub = hub;
            _channel = Channel.CreateBounded<ReadOnlyMemory<byte>>(
                new BoundedChannelOptions(capacity) { FullMode = BoundedChannelFullMode.DropOldest },
                chunk => Interlocked.Add(ref _droppedBytes, chunk.Length));
        }

        public ChannelReader<ReadOnlyMemory<byte>> Reader => _channel.Reader;

        /// <summary>Octets perdus parce que l'abonné était trop lent.</summary>
        public long DroppedBytes => Interlocked.Read(ref _droppedBytes);

        /// <summary>Jette le son en attente, pour repartir en direct.</summary>
        public void Drain()
        {
            while (_channel.Reader.TryRead(out _))
            {
            }
        }

        /// <summary>Ne reçoit plus rien ; le son déjà en attente reste lisible.</summary>
        public void Dispose()
        {
            _hub.Remove(this);
            _channel.Writer.TryComplete();
        }

        internal void Write(ReadOnlyMemory<byte> chunk) => _channel.Writer.TryWrite(chunk);
    }
}
