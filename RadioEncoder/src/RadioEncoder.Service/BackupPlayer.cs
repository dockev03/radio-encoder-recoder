using System.Threading.Channels;
using RadioEncoder.Core.Audio;

namespace RadioEncoder.Service;

/// <summary>Un FFmpeg qui lit le fichier de secours en boucle. Aucune méthode ne bloque, sauf WaitAsync.</summary>
internal sealed class BackupPlayer : IDisposable
{
    private readonly IFfmpegProcess _process;
    private readonly CancellationTokenSource _stop = new();

    /// <summary>Une seconde d'avance ; une fois pleine, FFmpeg attend.</summary>
    private readonly Channel<ReadOnlyMemory<byte>> _output =
        Channel.CreateBounded<ReadOnlyMemory<byte>>(AudioFormat.ChunksPerSecond);

    private volatile string? _error;

    public BackupPlayer(IFfmpegProcess process)
    {
        _process = process;
        _ = Task.Run(RunAsync);
    }

    /// <summary>Cause de l'arrêt ; null tant que FFmpeg tourne.</summary>
    public string? Error => _error;

    public bool TryRead(out ReadOnlyMemory<byte> chunk) => _output.Reader.TryRead(out chunk);

    /// <returns>false si FFmpeg s'est arrêté sans produire de son.</returns>
    public ValueTask<bool> WaitAsync(CancellationToken cancellationToken) =>
        _output.Reader.WaitToReadAsync(cancellationToken);

    public void Dispose()
    {
        // Tuer FFmpeg débloque la lecture ; RunAsync libère ensuite le reste.
        _stop.Cancel();
        _process.Kill();
    }

    private async Task RunAsync()
    {
        string? cause = null;
        try
        {
            while (true)
            {
                var chunk = new byte[AudioFormat.ChunkBytes];
                if (await _process.Output.ReadAtLeastAsync(chunk, chunk.Length, false, _stop.Token) < chunk.Length)
                {
                    break;
                }

                await _output.Writer.WriteAsync(chunk, _stop.Token);
            }
        }
        catch (Exception e)
        {
            cause = e.Message;
        }

        _error = _process.LastError ?? cause ?? "FFmpeg s'est arrêté (fichier de secours).";
        _output.Writer.TryComplete();
        _process.Dispose();
    }
}
