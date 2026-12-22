using System.Threading.Channels;
using RadioEncoder.Core.Journal;

namespace RadioEncoder.Service;

/// <summary>
/// Journal des événements. L'écriture se fait à part : un disque lent ou plein ne gêne ni la diffusion ni les mesures.
/// </summary>
public sealed class EventJournal(JournalStore store, ILogger<EventJournal> logger) : IHostedService
{
    private const int MaxPending = 1000;

    private readonly Channel<JournalEntry> _pending = Channel.CreateBounded<JournalEntry>(
        new BoundedChannelOptions(MaxPending) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    private Task _writing = Task.CompletedTask;

    public JournalStore Store => store;

    /// <summary>N'attend jamais et ne lève jamais d'exception.</summary>
    public void Add(JournalCategory category, string message, string? actor = null) =>
        _pending.Writer.TryWrite(new(DateTimeOffset.Now, category, actor, message));

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _writing = Task.Run(WriteAsync, CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <summary>Écrit ce qui reste avant l'arrêt.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _pending.Writer.TryComplete();
        await _writing.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private async Task WriteAsync()
    {
        var failing = false;
        await foreach (var entry in _pending.Reader.ReadAllAsync())
        {
            try
            {
                store.Append(entry);
                failing = false;
            }
            catch (Exception e)
            {
                if (!failing)
                {
                    failing = true;
                    logger.LogError("Journal des événements non écrit : {Error}", e.Message);
                }
            }
        }
    }
}
