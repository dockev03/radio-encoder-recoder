using System.Globalization;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using RadioEncoder.Core.Audio;

namespace RadioEncoder.Core.Streaming;

/// <summary>Le serveur a répondu, mais refuse la diffusion.</summary>
public sealed class IcecastRejectedException(int statusCode, string message) : IOException(message)
{
    public int StatusCode { get; } = statusCode;
}

/// <summary>Connexion source vers Icecast ou Liquidsoap (AzuraCast), par HTTP PUT.</summary>
public sealed class IcecastConnection : IDisposable
{
    private const int MaxResponseBytes = 8192;

    private readonly TcpClient _client;
    private readonly TimeSpan _sendStall;
    private Stream _stream = Stream.Null;
    private string _received = "";

    private IcecastConnection(TcpClient client, TimeSpan sendStall)
    {
        _client = client;
        _sendStall = sendStall;
    }

    public static async Task<IcecastConnection> ConnectAsync(
        StreamOptions options, StreamTimings timings, CancellationToken cancellationToken)
    {
        var password = (await File.ReadAllTextAsync(options.PasswordFile, cancellationToken)).TrimEnd('\r', '\n');
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(timings.Connect);

        // Tampon d'environ une seconde : un tampon plus grand masquerait longtemps un serveur figé.
        var client = new TcpClient { NoDelay = true, SendBufferSize = options.BitrateKbps * 1000 / 8 };
        var connection = new IcecastConnection(client, timings.SendStall);
        try
        {
            await client.ConnectAsync(options.Host, options.Port, timeout.Token);
            connection._stream = client.GetStream();
            if (options.Tls)
            {
                var tls = new SslStream(connection._stream);
                connection._stream = tls;
                await tls.AuthenticateAsClientAsync(
                    new SslClientAuthenticationOptions { TargetHost = options.Host }, timeout.Token);
            }

            await connection._stream.WriteAsync(BuildRequest(options, password), timeout.Token);
            CheckResponse(await connection.ReadResponseAsync(timeout.Token) ?? "");
            return connection;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            connection.Dispose();
            throw new TimeoutException("Le serveur de diffusion ne répond pas.");
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public async Task SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_sendStall);
        try
        {
            await _stream.WriteAsync(data, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Le serveur de diffusion ne reçoit plus les données.");
        }
    }

    /// <summary>
    /// Surveille le serveur pendant la diffusion ; ne se termine que par une exception.
    /// Liquidsoap accepte puis ferme aussitôt la connexion si le point de montage est occupé.
    /// </summary>
    public async Task WatchAsync(CancellationToken cancellationToken)
    {
        while (await ReadResponseAsync(cancellationToken) is { } response)
        {
            if (response.StartsWith("HTTP/", StringComparison.Ordinal))
            {
                CheckResponse(response);
            }
        }

        throw new IOException("Connexion fermée par le serveur (coupure ou point de montage occupé).");
    }

    public void Dispose()
    {
        _stream.Dispose();
        _client.Dispose();
    }

    private static byte[] BuildRequest(StreamOptions options, string password)
    {
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{options.Username}:{password}"));
        var host = options.Host.Contains(':') ? $"[{options.Host}]" : options.Host;
        string[] lines =
        [
            $"PUT {options.Mount} HTTP/1.1",
            string.Create(CultureInfo.InvariantCulture, $"Host: {host}:{options.Port}"),
            $"Authorization: Basic {credentials}",
            "User-Agent: RadioEncoder",
            $"Content-Type: {FfmpegArguments.ContentType(options.Codec)}",
            "Expect: 100-continue",
            "Ice-Public: 0",
            $"Ice-Name: {options.StationName}",
            string.Create(CultureInfo.InvariantCulture, $"Ice-Bitrate: {options.BitrateKbps}"),
        ];
        return Encoding.UTF8.GetBytes(string.Join("\r\n", lines) + "\r\n\r\n");
    }

    /// <summary>Prochain bloc d'en-têtes, ou null si le serveur a fermé la connexion.</summary>
    private async Task<string?> ReadResponseAsync(CancellationToken cancellationToken)
    {
        const string end = "\r\n\r\n";
        var buffer = new byte[1024];
        while (true)
        {
            var index = _received.IndexOf(end, StringComparison.Ordinal);
            if (index >= 0 || _received.Length > MaxResponseBytes)
            {
                var length = index >= 0 ? index + end.Length : _received.Length;
                var response = _received[..length];
                _received = _received[length..];
                return response;
            }

            var read = await _stream.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                var rest = _received;
                _received = "";
                return rest.Length > 0 ? rest : null;
            }

            _received += Encoding.Latin1.GetString(buffer, 0, read);
        }
    }

    private static void CheckResponse(string response)
    {
        var parts = response.Split('\r', 2)[0].Split(' ', 3);
        if (!parts[0].StartsWith("HTTP/", StringComparison.Ordinal)
            || parts.Length < 2
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var status))
        {
            throw new IOException("Réponse inattendue du serveur de diffusion.");
        }

        if (status is 100 or 200)
        {
            return;
        }

        throw new IcecastRejectedException(status, status switch
        {
            401 => "Identifiants refusés par le serveur (401).",
            403 => "Point de montage occupé ou accès refusé (403).",
            404 => "Point de montage inconnu (404).",
            _ => $"Diffusion refusée par le serveur ({status}).",
        });
    }
}
