using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using RadioEncoder.Web.Accounts;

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
        builder.Services.Configure<AzuraCastOptions>(builder.Configuration.GetSection(AzuraCastOptions.Section));
        builder.Services.AddSingleton<AzuraCastClient>();
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<AccountStore>();
        builder.Services.AddSingleton<SessionStore>();
        builder.Services.AddSingleton<AttemptLimiter>();
        builder.Services.AddSingleton<AccountApi>();

        var app = builder.Build();
        if (string.IsNullOrEmpty(app.Configuration["urls"]))
        {
            app.Urls.Add(DashboardOptions.DefaultUrl);
        }

        app.Use(ProtectAsync);
        app.Use(AuthorizeAsync);
        MapPage(app);
        MapApi(app);
        app.Services.GetRequiredService<AccountApi>().Map(app);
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

    /// <summary>Les lectures sont ouvertes par défaut ; une commande sans droit déclaré est refusée.</summary>
    private static async Task AuthorizeAsync(HttpContext context, RequestDelegate next)
    {
        var endpoint = context.GetEndpoint();
        var command = !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method);
        var required = endpoint?.Metadata.GetMetadata<Access>() is { } access
            ? access.Role
            : command && endpoint is not null ? Role.Admin : null;
        if (required is { } role)
        {
            var account = context.RequestServices.GetRequiredService<SessionStore>().Current(context, renew: command);
            if (account is null || account.Role < role)
            {
                var refusal = account is null
                    ? AccountApi.Error(401, "locked", "Commandes verrouillées : saisir son code.")
                    : AccountApi.Error(403, "role_required", "Ce compte n'a pas le droit de faire cette action.");
                await refusal.ExecuteAsync(context);
                return;
            }

            context.Items[typeof(Account)] = account;
        }

        await next(context);
    }

    private static string? Actor(HttpContext context) => (context.Items[typeof(Account)] as Account)?.Name;

    private static void MapPage(WebApplication app)
    {
        var station = app.Services.GetRequiredService<IOptions<StationOptions>>().Value;

        IResult Page(string file)
        {
            var name = string.IsNullOrWhiteSpace(station.Name) ? "Radio" : station.Name.Trim();
            var logo = Logo(station) is null
                ? ""
                : """<img class="station-logo" src="/station/logo" alt="">""";
            var page = Encoding.UTF8.GetString(Resource(file))
                .Replace("{{station_logo}}", logo)
                .Replace("{{station_name}}", HtmlEncoder.Default.Encode(name));
            return Results.Content(page, "text/html; charset=utf-8");
        }

        app.MapGet("/", () => Page("index.html"));
        app.MapGet("/tv", () => Page("tv.html"));

        app.MapGet("/static/dashboard.js",
            () => Results.Bytes(Resource("dashboard.js"), "text/javascript; charset=utf-8"));
        app.MapGet("/static/tv.js", () => Results.Bytes(Resource("tv.js"), "text/javascript; charset=utf-8"));
        app.MapGet("/static/tv.css", () => Results.Bytes(Resource("tv.css"), "text/css; charset=utf-8"));
        app.MapGet("/static/accounts.js",
            () => Results.Bytes(Resource("accounts.js"), "text/javascript; charset=utf-8"));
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
        var sessions = app.Services.GetRequiredService<SessionStore>();
        HealthEndpoint.Map(app, service);

        var azuraCast = app.Services.GetRequiredService<AzuraCastClient>();
        app.MapGet("/api/azuracast", async () => Results.Json(await azuraCast.ReadAsync(), Json));

        app.MapGet("/api/status", async (HttpContext context) =>
        {
            var response = await service.SendAsync(HttpMethod.Get, "/api/status");
            var encoder = response is { Status: 200 } ? JsonNode.Parse(response.Value.Body)?.AsObject() : null;
            var (system, network) = monitor.Read();
            var status = encoder ?? [];
            status["user"] = JsonSerializer.SerializeToNode(AccountApi.Describe(sessions.Current(context)));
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

        void MapCommand(string path, Role role, bool wait = true) =>
            // Deux paramètres : avec le seul HttpContext, ASP.NET y voit un RequestDelegate et ignore la réponse.
            app.MapPost(path, async (HttpContext context, HttpRequest request) => await ForwardAsync(
                    service, HttpMethod.Post, path, await BodyAsync(request), wait, Actor(context)))
                .WithMetadata(new Access(role));

        MapCommand("/api/recording/start", Role.Operator);
        MapCommand("/api/recording/pause", Role.Operator);
        MapCommand("/api/recording/resume", Role.Operator);
        MapCommand("/api/recording/stop", Role.Operator, wait: false);
        MapCommand("/api/stream/start", Role.Operator);
        MapCommand("/api/stream/stop", Role.Operator);
        MapCommand("/api/processing", Role.Operator);
        MapCommand("/api/automation", Role.Admin);

        const string Directories = "/api/filesystem/directories";
        MapCommand(Directories, Role.Operator);
        app.MapGet(Directories, (HttpRequest request) =>
                ForwardAsync(service, HttpMethod.Get, Directories + request.QueryString.ToUriComponent()))
            .WithMetadata(new Access(Role.Operator));

        const string Journal = "/api/journal";
        app.MapGet(Journal, (HttpRequest request) =>
                ForwardAsync(service, HttpMethod.Get, Journal + request.QueryString.ToUriComponent()))
            .WithMetadata(new Access(Role.Admin));
    }

    private static async Task<IResult> ForwardAsync(
        ServiceClient service, HttpMethod method, string path, string? body = null, bool wait = true,
        string? actor = null)
    {
        var response = await service.SendAsync(method, path, body, wait, actor);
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
