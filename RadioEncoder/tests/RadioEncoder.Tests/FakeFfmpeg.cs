using System.Collections.Concurrent;
using System.IO.Pipelines;
using RadioEncoder.Core.Audio;

namespace RadioEncoder.Tests;

/// <summary>FFmpeg simulé : la capture produit du son sur commande, l'encodeur recopie son entrée (vers un fichier s'il enregistre).</summary>
internal sealed class FakeFfmpeg : IFfmpeg
{
    public ConcurrentQueue<FakeProcess> Captures { get; } = new();

    public ConcurrentQueue<FakeProcess> Encoders { get; } = new();

    /// <summary>Traitements du son : leur sortie est produite sur commande, comme la capture.</summary>
    public ConcurrentQueue<FakeProcess> Processors { get; } = new();

    /// <summary>Écoutes du retour antenne : leur sortie est produite sur commande.</summary>
    public ConcurrentQueue<FakeProcess> Listeners { get; } = new();

    /// <summary>Lectures du fichier de secours : leur sortie est produite sur commande.</summary>
    public ConcurrentQueue<FakeProcess> Backups { get; } = new();

    /// <summary>Erreur à simuler au lancement d'un traitement.</summary>
    public string? ProcessorStartError { get; set; }

    /// <summary>Erreur à simuler lors de l'encodage d'un enregistrement.</summary>
    public string? RecordError { get; set; }

    public IFfmpegProcess Start(IReadOnlyList<string> arguments)
    {
        if (arguments[^1] != "pipe:1")
        {
            return new FakeProcess(File.Create(arguments[^1])) { LastError = RecordError };
        }

        if (arguments.Contains("-af"))
        {
            if (ProcessorStartError is { } error)
            {
                throw new InvalidOperationException(error);
            }

            var processor = new FakeProcess(echo: false);
            Processors.Enqueue(processor);
            return processor;
        }

        if (arguments.Contains("-stream_loop"))
        {
            var backup = new FakeProcess(echo: false);
            Backups.Enqueue(backup);
            return backup;
        }

        if (arguments.Contains("-protocol_whitelist"))
        {
            var listener = new FakeProcess(echo: false);
            Listeners.Enqueue(listener);
            return listener;
        }

        var encoder = arguments.Contains("pipe:0");
        var process = new FakeProcess(echo: encoder);
        (encoder ? Encoders : Captures).Enqueue(process);
        return process;
    }

    internal sealed class FakeProcess : IFfmpegProcess
    {
        private readonly Pipe _output = new();

        public FakeProcess(bool echo)
        {
            Input = echo ? _output.Writer.AsStream() : Stream.Null;
            Output = _output.Reader.AsStream();
        }

        public FakeProcess(FileStream file)
        {
            Input = file;
            Output = Stream.Null;
        }

        public Stream Input { get; }

        public Stream Output { get; }

        public string? LastError { get; set; }

        public bool Disposed { get; private set; }

        public async Task EmitAsync(byte value)
        {
            var chunk = new byte[AudioFormat.ChunkBytes];
            Array.Fill(chunk, value);
            await _output.Writer.WriteAsync(chunk);
        }

        public async Task WriteAsync(byte[] chunk) => await _output.Writer.WriteAsync(chunk);

        public void Kill() => _output.Writer.Complete();

        public Task<int> WaitForExitAsync(CancellationToken cancellationToken) =>
            Task.FromResult(LastError is null ? 0 : 1);

        public void Dispose()
        {
            Kill();
            Disposed = true;
        }
    }
}
