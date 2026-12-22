using System.Text.Json.Nodes;

namespace RadioEncoder.Web;

/// <summary>État de santé, lu sans compte (voyant AntennaLive, PC de secours). Ni adresse ni message d'erreur.</summary>
public static class HealthEndpoint
{
    private static readonly string[] Critical = ["silence", "left_lost", "right_lost"];

    public static void Map(WebApplication app, ServiceClient service) =>
        app.MapGet("/health", () => CheckAsync(service));

    private static async Task<IResult> CheckAsync(ServiceClient service)
    {
        var status = await ReadAsync(service, "/api/status");
        var audio = await ReadAsync(service, "/api/audio");
        var capture = (string?)status?["capture"]?["state"];
        var stream = (string?)status?["stream"]?["state"];
        var requested = (bool?)status?["stream"]?["requested"];
        var alerts = audio?["alerts"]?.AsObject()
            .Where(a => (bool?)a.Value == true)
            .Select(a => a.Key)
            .ToArray() ?? [];

        var down = capture != "running" || !((bool?)audio?["source_available"] ?? false);
        var degraded = (requested == true && stream != "live") || alerts.Intersect(Critical).Any();
        return Results.Json(
            new
            {
                status = down ? "down" : degraded ? "degraded" : "ok",
                service = status is not null,
                capture,
                stream,
                requested,
                alerts,
            },
            statusCode: down ? 503 : 200);
    }

    private static async Task<JsonNode?> ReadAsync(ServiceClient service, string path) =>
        await service.SendAsync(HttpMethod.Get, path) is { Status: 200 } r ? JsonNode.Parse(r.Body) : null;
}
