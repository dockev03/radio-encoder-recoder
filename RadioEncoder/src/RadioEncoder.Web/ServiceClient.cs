using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Options;

namespace RadioEncoder.Web;

/// <summary>Appels à l'API du service, sur son socket Unix.</summary>
public sealed class ServiceClient : IDisposable
{
    /// <summary>Même nom que côté service.</summary>
    private const string ActorHeader = "X-Encoder-Actor";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private readonly HttpClient _http;

    public ServiceClient(IOptions<DashboardOptions> options)
    {
        var endpoint = new UnixDomainSocketEndPoint(options.Value.EffectiveSocket);
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, cancellationToken) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(endpoint, cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        _http = new(handler)
        {
            BaseAddress = new("http://service"),
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        };
    }

    /// <param name="wait">false : sans limite de temps, pour l'encodage d'un long enregistrement.</param>
    /// <param name="actor">Compte à l'origine de la commande, pour le journal.</param>
    /// <returns>Code et corps JSON de la réponse ; null : service injoignable.</returns>
    public async Task<(int Status, string Body)?> SendAsync(
        HttpMethod method, string path, string? body = null, bool wait = true, string? actor = null)
    {
        // Non lié à la requête du navigateur : une commande lancée va jusqu'au bout.
        using var timeout = new CancellationTokenSource();
        if (wait)
        {
            timeout.CancelAfter(Timeout);
        }

        using var request = new HttpRequestMessage(method, path);
        if (actor is not null)
        {
            request.Headers.Add(ActorHeader, Uri.EscapeDataString(actor));
        }

        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        try
        {
            using var response = await _http.SendAsync(request, timeout.Token);
            return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(timeout.Token));
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
        {
            return null;
        }
    }

    public void Dispose() => _http.Dispose();
}
