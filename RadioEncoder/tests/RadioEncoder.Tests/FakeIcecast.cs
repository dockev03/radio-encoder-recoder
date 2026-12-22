using System.Net;
using System.Net.Sockets;
using System.Text;

namespace RadioEncoder.Tests;

/// <summary>Serveur local minimal : le test choisit la réponse à chaque connexion.</summary>
internal sealed class FakeIcecast : IDisposable
{
    public const string Accept = "HTTP/1.1 100 Continue\r\n\r\n";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    public FakeIcecast()
    {
        // Petit tampon de réception, pour simuler vite un serveur figé.
        _listener.Server.ReceiveBufferSize = 8192;
        _listener.Start();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public async Task<Client> AcceptAsync(string? response)
    {
        var client = await _listener.AcceptTcpClientAsync().WaitAsync(Wait.Limit);
        var stream = client.GetStream();
        var request = new StringBuilder();
        var one = new byte[1];
        while (!request.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            await stream.ReadExactlyAsync(one).AsTask().WaitAsync(Wait.Limit);
            request.Append((char)one[0]);
        }

        var accepted = new Client(client, request.ToString());
        if (response is not null)
        {
            await accepted.RespondAsync(response);
        }

        return accepted;
    }

    public void Dispose() => _listener.Dispose();

    internal sealed class Client(TcpClient client, string request) : IDisposable
    {
        public string Request { get; } = request;

        public async Task RespondAsync(string response) =>
            await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(response));

        public async Task<byte> ReadByteAsync()
        {
            var one = new byte[1];
            await client.GetStream().ReadExactlyAsync(one).AsTask().WaitAsync(Wait.Limit);
            return one[0];
        }

        public void Dispose() => client.Dispose();
    }
}

internal static class Wait
{
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    public static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(Limit);
        while (!condition())
        {
            await Task.Delay(5, timeout.Token);
        }
    }
}
