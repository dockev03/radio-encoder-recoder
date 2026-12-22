using System.Diagnostics;

namespace RadioEncoder.Core.Audio;

public interface IFfmpeg
{
    IFfmpegProcess Start(IReadOnlyList<string> arguments);
}

/// <summary>Processus FFmpeg en cours. Le libérer tue le processus.</summary>
public interface IFfmpegProcess : IDisposable
{
    Stream Input { get; }

    Stream Output { get; }

    /// <summary>Dernière ligne écrite par FFmpeg sur sa sortie d'erreur.</summary>
    string? LastError { get; }

    /// <summary>Arrête le processus, ce qui débloque les lectures et écritures en cours.</summary>
    void Kill();
}

public sealed class Ffmpeg(string path) : IFfmpeg
{
    public IFfmpegProcess Start(IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo(path)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var argument in (string[])["-hide_banner", "-nostats", "-loglevel", "error", .. arguments])
        {
            info.ArgumentList.Add(argument);
        }

        return new RunningProcess(info);
    }

    private sealed class RunningProcess : IFfmpegProcess
    {
        private readonly Process _process;
        private volatile string? _lastError;

        public RunningProcess(ProcessStartInfo info)
        {
            _process = new Process { StartInfo = info };
            _process.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                {
                    _lastError = e.Data.Trim();
                }
            };

            try
            {
                _process.Start();
            }
            catch
            {
                _process.Dispose();
                throw;
            }

            _process.BeginErrorReadLine();
        }

        public Stream Input => _process.StandardInput.BaseStream;

        public Stream Output => _process.StandardOutput.BaseStream;

        public string? LastError => _lastError;

        public void Kill()
        {
            try
            {
                _process.Kill();
            }
            catch (InvalidOperationException)
            {
                // Déjà terminé.
            }
        }

        public void Dispose()
        {
            Kill();
            _process.Dispose();
        }
    }
}
