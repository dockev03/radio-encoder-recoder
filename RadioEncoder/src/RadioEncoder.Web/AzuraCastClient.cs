using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace RadioEncoder.Web;

public sealed class AzuraCastOptions
{
    public const string Section = "AzuraCast";

    /// <summary>Adresse publique d'AzuraCast ; vide : rien n'est interrogé.</summary>
    public string Url { get; set; } = "";

    /// <summary>Nom court ou numéro de la station.</summary>
    public string Station { get; set; } = "";
}

public sealed record NextShow(string Name, long StartsIn);

public sealed record AzuraCastStatus(bool Configured, bool Available, int? Listeners, NextShow? Next);

/// <summary>Auditeurs et planning, lus sur l'API publique d'AzuraCast et gardés quelques secondes.</summary>
public sealed class AzuraCastClient : IDisposable
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(15);

    private readonly SemaphoreSlim _refresh = new(1, 1);
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly Uri? _root;
    private readonly string _station;

    private DateTimeOffset _readAt = DateTimeOffset.MinValue;
    private JsonNode? _nowPlaying;
    private JsonNode? _schedule;

    public AzuraCastClient(IOptions<AzuraCastOptions> options, TimeProvider time, HttpMessageHandler? handler = null)
    {
        _time = time;
        _station = Uri.EscapeDataString(options.Value.Station.Trim());
        if (_station.Length > 0
            && Uri.TryCreate(options.Value.Url.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var root)
            && root.Scheme is "http" or "https")
        {
            _root = root;
        }

        _http = handler is null ? new() : new(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromSeconds(5);
        _http.MaxResponseContentBufferSize = 1024 * 1024;
    }

    public async Task<AzuraCastStatus> ReadAsync()
    {
        if (_root is null)
        {
            return new(false, false, null, null);
        }

        await _refresh.WaitAsync();
        try
        {
            // Les échecs sont gardés aussi : une panne ne multiplie pas les appels.
            if (_time.GetUtcNow() - _readAt >= Lifetime)
            {
                var nowPlaying = GetAsync($"api/nowplaying/{_station}");
                var schedule = GetAsync($"api/station/{_station}/schedule?rows=10");
                _nowPlaying = await nowPlaying;
                _schedule = await schedule;
                _readAt = _time.GetUtcNow();
            }

            var listeners = Number(Property(Property(_nowPlaying, "listeners"), "total"));
            return new(true, listeners is not null, (int?)listeners, Next(_time.GetUtcNow().ToUnixTimeSeconds()));
        }
        finally
        {
            _refresh.Release();
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        _refresh.Dispose();
    }

    private NextShow? Next(long now) => (_schedule as JsonArray)?
        .Select(item => (
            Name: Text(Property(item, "name")) ?? Text(Property(item, "title")),
            Start: Number(Property(item, "start_timestamp"))))
        .Where(item => item.Name is not null && item.Start > now)
        .OrderBy(item => item.Start)
        .Select(item => new NextShow(item.Name!, item.Start!.Value - now))
        .FirstOrDefault();

    private async Task<JsonNode?> GetAsync(string path)
    {
        try
        {
            return JsonNode.Parse(await _http.GetStringAsync(new Uri(_root!, path)));
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException)
        {
            return null;
        }
    }

    private static JsonNode? Property(JsonNode? node, string name) => (node as JsonObject)?[name];

    private static long? Number(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<long>(out var number) ? number : null;

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;
}
