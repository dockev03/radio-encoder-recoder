using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace RadioEncoder.Web;

/// <summary>Dashboard : la page, puis un relais vers l'API du service.</summary>
public static class DashboardHost
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private static readonly Dictionary<string, string> LogoTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".webp"] = "image/webp",
        [".svg"] = "image/svg+xml",
    };

    public static WebApplication Create(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        configure?.Invoke(builder);
        builder.Services.Configure<DashboardOptions>(builder.Configuration.GetSection("Dashboard"));
        builder.Services.Configure<StationOptions>(builder.Configuration.GetSection(StationOptions.Section));
        builder.Services.AddSingleton<ServiceClient>();
        builder.Services.AddSingleton<SystemMonitor>();

        var app = builder.Build();
        if (string.IsNullOrEmpty(app.Configuration["urls"]))
        {
            app.Urls.Add(DashboardOptions.DefaultUrl);
        }

        app.Use(ProtectAsync);
        MapPage(app);
        MapApi(app);
        return app;
    }

    private static async Task ProtectAsync(HttpContext context, RequestDelegate next)
    {
        var headers = context.Response.Headers;
        headers.ContentSecurityPolicy = "default-src 'self'; frame-ancestors 'none'; base-uri 'none'";
        headers.XContentTypeOptions = "nosniff";
        headers.CacheControl = "no-store";

        // CSRF : une page tierce ne peut pas envoyer de JSON sans requête CORS préalable, refusée ici.
        if (HttpMethods.IsPost(context.Request.Method) && !context.Request.HasJsonContentType())
        {
            context.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
            await context.Response.WriteAsJsonAsync(new { success = false, error = "json_required" });
            return;
        }

        await next(context);
    }

    private static void MapPage(WebApplication app)
    {
        var station = app.Services.GetRequiredService<IOptions<StationOptions>>().Value;

        app.MapGet("/", () =>
        {
            var name = string.IsNullOrWhiteSpace(station.Name) ? "Radio" : station.Name.Trim();
            var logo = Logo(station) is null
                ? ""
                : """<img class="station-logo" src="/station/logo" alt="">""";
            var page = Encoding.UTF8.GetString(Resource("index.html"))
                .Replace("{{station_logo}}", logo)
                .Replace("{{station_name}}", HtmlEncoder.Default.Encode(name));
            return Results.Content(page, "text/html; charset=utf-8");
        });

        app.MapGet("/static/dashboard.js",
            () => Results.Bytes(Resource("dashboard.js"), "text/javascript; charset=utf-8"));
        app.MapGet("/static/style.css",
            () => Results.Bytes(Resource("style.css"), "text/css; charset=utf-8"));

        app.MapGet("/station/logo", (HttpContext context) =>
        {
            if (Logo(station) is not { } logo)
            {
                return Results.NotFound();
            }

            // Un SVG ouvert directement ne doit exécuter aucun script.
            context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
            return Results.File(logo, LogoTypes[Path.GetExtension(logo)]);
        });
    }

    private static void MapApi(WebApplication app)
    {
        var monitor = app.Services.GetRequiredService<SystemMonitor>();
        var service = app.Services.GetRequiredService<ServiceClient>();

        app.MapGet("/api/status", async () =>
        {
            var response = await service.SendAsync(HttpMethod.Get, "/api/status");
            var encoder = response is { Status: 200 } ? JsonNode.Parse(response.Value.Body)?.AsObject() : null;
            var (system, network) = monitor.Read();
            var status = encoder ?? [];
            status["service"] = encoder is not null;
            status["ready"] = network.Connected && (string?)encoder?["capture"]?["state"] == "running";
            status["system"] = JsonSerializer.SerializeToNode(system, Json);
            status["network"] = JsonSerializer.SerializeToNode(network, Json);
            return Results.Content(status.ToJsonString(), "application/json");
        });

        foreach (var path in (string[])["/api/audio", "/api/audio/waveform", "/api/recording/status"])
        {
            app.MapGet(path, () => ForwardAsync(service, HttpMethod.Get, path));
        }

        foreach (var command in (string[])["start", "pause", "resume", "stop"])
        {
            var path = $"/api/recording/{command}";
            app.MapPost(path, async (HttpRequest request) => await ForwardAsync(
                service, HttpMethod.Post, path, await BodyAsync(request), wait: command != "stop"));
        }

        app.MapPost("/api/processing", async (HttpRequest request) =>
            await ForwardAsync(service, HttpMethod.Post, "/api/processing", await BodyAsync(request)));

        foreach (var path in (string[])["/api/stream/start", "/api/stream/stop", "/api/automation"])
        {
            app.MapPost(path, async (HttpRequest request) =>
                await ForwardAsync(service, HttpMethod.Post, path, await BodyAsync(request)));
        }

        const string Directories = "/api/filesystem/directories";
        app.MapGet(Directories, (HttpRequest request) =>
            ForwardAsync(service, HttpMethod.Get, Directories + request.QueryString.ToUriComponent()));
        app.MapPost(Directories, async (HttpRequest request) =>
            await ForwardAsync(service, HttpMethod.Post, Directories, await BodyAsync(request)));
    }

    private static async Task<IResult> ForwardAsync(
        ServiceClient service, HttpMethod method, string path, string? body = null, bool wait = true)
    {
        var response = await service.SendAsync(method, path, body, wait);
        return response is { } r
            ? Results.Content(r.Body, "application/json", statusCode: r.Status)
            : Results.Json(new { success = false, error = "service_unavailable" }, statusCode: 503);
    }

    private static async Task<string> BodyAsync(HttpRequest request)
    {
        using var reader = new StreamReader(request.Body, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    private static string? Logo(StationOptions station) =>
        LogoTypes.ContainsKey(Path.GetExtension(station.Logo)) && File.Exists(station.Logo)
            ? Path.GetFullPath(station.Logo)
            : null;

    private static byte[] Resource(string name)
    {
        using var stream = typeof(DashboardHost).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Ressource absente : {name}");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
