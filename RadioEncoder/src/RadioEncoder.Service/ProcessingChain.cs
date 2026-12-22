using System.Collections.Concurrent;
using System.Threading.Channels;
using RadioEncoder.Core.Audio;

namespace RadioEncoder.Service;

/// <summary>Un FFmpeg de traitement. Aucune méthode ne bloque : l'appelant est sur le chemin de l'antenne.</summary>
internal sealed class ProcessingChain : IDisposable
{
    private readonly IFfmpegProcess _process;
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<ReadOnlyMemory<byte>> _input;
    private readonly ConcurrentQueue<ReadOnlyMemory<byte>> _output = new();
    private volatile string? _error;

    /// <param name="capacity">Blocs en attente si FFmpeg est lent ; au-delà, les plus anciens sont perdus.</param>
    public ProcessingChain(IFfmpegProcess process, int capacity)
    {
        _process = process;
        _input = Channel.CreateBounded<ReadOnlyMemory<byte>>(
            new BoundedChannelOptions(capacity) { FullMode = BoundedChannelFullMode.DropOldest });
        _ = Task.Run(RunAsync);
    }

    /// <summary>Cause de l'arrêt ; null tant que FFmpeg tourne.</summary>
    public string? Error => _error;

    public void Write(ReadOnlyMemory<byte> chunk) => _input.Writer.TryWrite(chunk);

    public bool TryRead(out ReadOnlyMemory<byte> chunk) => _output.TryDequeue(out chunk);

    public void Dispose()
    {
        // Tuer FFmpeg débloque les lectures et écritures ; RunAsync libère ensuite le reste.
        _stop.Cancel();
        _process.Kill();
    }

    private async Task RunAsync()
    {
        var feed = FeedAsync();
        var read = ReadAsync();
        var first = await Task.WhenAny(feed, read);
        _error = _process.LastError ?? first.Exception?.InnerException?.Message ?? "FFmpeg s'est arrêté (traitement).";
        _process.Kill();
        _input.Writer.TryComplete();
        await Task.WhenAll(feed, read).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _process.Dispose();
    }

    private async Task FeedAsync()
    {
        await foreach (var chunk in _input.Reader.ReadAllAsync(_stop.Token))
        {
            await _process.Input.WriteAsync(chunk, _stop.Token);
            await _process.Input.FlushAsync(_stop.Token);
        }
    }

    private async Task ReadAsync()
    {
        while (true)
        {
            var chunk = new byte[AudioFormat.ChunkBytes];
            if (await _process.Output.ReadAtLeastAsync(chunk, chunk.Length, false, _stop.Token) < chunk.Length)
            {
                return;
            }

            _output.Enqueue(chunk);
        }
    }
}
