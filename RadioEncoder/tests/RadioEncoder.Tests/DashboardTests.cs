using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using RadioEncoder.Core.Audio;
using RadioEncoder.Service;
using RadioEncoder.Web;
using RadioEncoder.Web.Accounts;
using Xunit;

namespace RadioEncoder.Tests;

/// <summary>Dashboard relié au service par son socket Unix, avec un FFmpeg simulé.</summary>
public sealed class DashboardTests : IAsyncLifetime
{
    private readonly string _base = Directory.CreateTempSubdirectory("web-").FullName;
    private readonly FakeFfmpeg _ffmpeg = new();
    private readonly HttpClient _client = new();
    private IHost? _service;
    private WebApplication? _dashboard;

    private string Socket => Path.Combine(_base, "api.sock");

    private string Recordings => Path.Combine(_base, "recordings");

    public async Task InitializeAsync()
    {
        _dashboard = DashboardHost.Create(
            ["--urls=http://127.0.0.1:0", $"--Dashboard:Socket={Socket}",
                $"--Dashboard:DataDirectory={Path.Combine(_base, "web")}", "--Station:Name=<Radio> Démo"]);
        await _dashboard.StartAsync();
        _client.BaseAddress = new(_dashboard.Urls.First());

        var account = _dashboard.Services.GetRequiredService<AccountStore>().Create("Démo", Role.Admin, "482915");
        var unlock = await PostAsync("/api/session/unlock", new { id = account.Id, pin = "482915" });
        Assert.Equal(HttpStatusCode.OK, unlock.Status);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _dashboard!.DisposeAsync();
        if (_service is not null)
        {
            await _service.StopAsync();
            _service.Dispose();
        }

        Directory.Delete(_base, recursive: true);
    }

    private async Task StartServiceAsync(string filters = "", string silenceSeconds = "10")
    {
        var builder = EncoderHost.CreateBuilder([]);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Api:Enabled"] = "true",
            ["Api:Socket"] = Socket,
            ["Api:AllowedRoots:0"] = _base,
            ["Capture:Source"] = "test",
            ["Processing:Filters"] = filters,
            ["Meter:SilenceSeconds"] = silenceSeconds,
            ["Recording:Directory"] = Recordings,
            ["Journal:Directory"] = Path.Combine(_base, "journal"),
            ["Recording:StateDirectory"] = Path.Combine(_base, "state"),
        });
        builder.Services.Replace(ServiceDescriptor.Singleton<IFfmpeg>(_ffmpeg));
        _service = builder.Build();
        await _service.StartAsync();
    }

    private async Task<JsonElement> GetAsync(string path) =>
        await _client.GetFromJsonAsync<JsonElement>(path);

    private async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(string path, object body)
    {
        using var response = await _client.PostAsJsonAsync(path, body);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>());
    }

    /// <summary>Envoie du son jusqu'à ce que la condition soit remplie.</summary>
    private async Task SoundUntilAsync(Func<Task<bool>> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!await condition())
        {
            if (_ffmpeg.Captures.TryPeek(out var capture))
            {
                await capture.EmitAsync(1);
            }

            await Task.Delay(20, timeout.Token);
        }
    }

    [Fact]
    public async Task Page_ShowsEscapedStationName_WithStrictHeaders()
    {
        using var response = await _client.GetAsync("/");
        var page = await response.Content.ReadAsStringAsync();

        Assert.Contains("&lt;Radio&gt;", page);
        Assert.DoesNotContain("{{", page);
        Assert.Contains("id=\"left-sat\"", page);
        Assert.Contains("id=\"audio-alerts\"", page);
        Assert.Contains("id=\"lufs-integrated\"", page);
        Assert.Contains("id=\"correlation\"", page);
        Assert.Contains("default-src 'self'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/static/dashboard.js")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/static/style.css")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/station/logo")).StatusCode);
    }

    [Fact]
    public async Task TvPage_IsReadOnly_AndOpenWithoutAccount()
    {
        using var anonymous = new HttpClient { BaseAddress = _client.BaseAddress };
        var page = await anonymous.GetStringAsync("/tv");
        var script = await anonymous.GetStringAsync("/static/tv.js");

        Assert.Contains("&lt;Radio&gt;", page);
        Assert.DoesNotContain("{{", page);
        Assert.DoesNotContain("<button", page);
        Assert.DoesNotContain("<input", page);
        Assert.DoesNotContain("<select", page);
        Assert.DoesNotContain("POST", script);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/static/tv.css")).StatusCode);
    }

    [Fact]
    public async Task Post_WithoutJson_IsRefused()
    {
        using var content = new StringContent("{}", Encoding.UTF8, "text/plain");
        using var response = await _client.PostAsync("/api/recording/start", content);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task ServiceDown_IsReported()
    {
        var status = await GetAsync("/api/status");
        Assert.False(status.GetProperty("service").GetBoolean());
        Assert.False(status.GetProperty("ready").GetBoolean());
        Assert.True(status.TryGetProperty("system", out _));

        using var audio = await _client.GetAsync("/api/audio");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, audio.StatusCode);

        using var health = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, health.StatusCode);
        var body = await health.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("down", body.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("requested").ValueKind);
    }

    [Fact]
    public async Task StatusAndLevels_ComeFromService()
    {
        await StartServiceAsync();
        await SoundUntilAsync(async () => (await GetAsync("/api/audio")).GetProperty("source_available").GetBoolean());

        var status = await GetAsync("/api/status");
        Assert.True(status.GetProperty("service").GetBoolean());
        Assert.Equal("running", status.GetProperty("capture").GetProperty("state").GetString());
        Assert.False(status.GetProperty("stream").GetProperty("auto_start").GetBoolean());
        Assert.Equal(Recordings, status.GetProperty("recording").GetProperty("directory").GetString());

        var audio = await GetAsync("/api/audio");
        foreach (var key in (string[])["momentary_lufs", "short_term_lufs", "integrated_lufs", "correlation", "mono"])
        {
            Assert.True(audio.TryGetProperty(key, out _), key);
        }

        var alerts = audio.GetProperty("alerts");
        Assert.False(alerts.GetProperty("left_clipping").GetBoolean());
        Assert.False(alerts.GetProperty("phase_inverted").GetBoolean());
        Assert.NotEmpty((await GetAsync("/api/audio/waveform")).GetProperty("points").EnumerateArray());
        var health = await GetAsync("/health");
        Assert.Equal("ok", health.GetProperty("status").GetString());
        Assert.False(health.GetProperty("requested").GetBoolean());
    }

    [Fact]
    public async Task Health_IsDegraded_OnSilence()
    {
        await StartServiceAsync(silenceSeconds: "1");

        // Le son simulé est une tension continue : une fois retirée, c'est un blanc.
        await SoundUntilAsync(async () =>
        {
            using var response = await _client.GetAsync("/health");
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            return body.GetProperty("status").GetString() == "degraded";
        });
    }

    [Fact]
    public async Task Recording_IsDrivenFromDashboard()
    {
        await StartServiceAsync();
        await SoundUntilAsync(
            async () => (await GetAsync("/api/status")).GetProperty("capture").GetProperty("state").GetString() == "running");

        var start = await PostAsync("/api/recording/start", new { filename = "emission", format = "wav", processed = true });
        Assert.Equal(HttpStatusCode.OK, start.Status);
        await SoundUntilAsync(async () => (await GetAsync("/api/recording/status")).GetProperty("duration").GetDouble() > 0);
        var status = await GetAsync("/api/recording/status");
        Assert.Equal("recording", status.GetProperty("status").GetString());
        Assert.True(status.GetProperty("processed").GetBoolean());
        Assert.True(status.GetProperty("total_size").GetInt64() > 0);
        Assert.True(status.GetProperty("disk_free").GetInt64() > 0);

        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/recording/pause", new { })).Status);
        var again = await PostAsync("/api/recording/pause", new { });
        Assert.Equal(HttpStatusCode.Conflict, again.Status);
        Assert.Equal("not_recording", again.Body.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/recording/resume", new { })).Status);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/recording/stop", new { })).Status);
        Assert.True(File.Exists(Path.Combine(Recordings, "emission.wav")));

        // L'auteur, accents compris, arrive jusqu'au journal du service.
        await SoundUntilAsync(async () => (await JournalAsync("recording")).Any(
            e => e.GetProperty("message").GetString() == "Enregistrement terminé"));
        var started = (await JournalAsync("recording")).Single(
            e => e.GetProperty("message").GetString() == "Enregistrement démarré : emission");
        Assert.Equal("Démo", started.GetProperty("actor").GetString());

        var collision = await PostAsync("/api/recording/start", new { filename = "emission", format = "wav" });
        Assert.Equal(HttpStatusCode.Conflict, collision.Status);
        Assert.Equal("file_exists", collision.Body.GetProperty("error").GetString());
        Assert.Equal(Path.Combine(Recordings, "emission.wav"), collision.Body.GetProperty("file").GetString());
    }

    [Fact]
    public async Task StreamAndAutomation_AreDrivenFromDashboard()
    {
        await StartServiceAsync();
        var refused = await PostAsync("/api/stream/start", new { });
        Assert.Equal(HttpStatusCode.Conflict, refused.Status);
        Assert.Equal("not_configured", refused.Body.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/stream/stop", new { })).Status);

        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/api/automation", new { })).Status);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/automation", new { auto_record = true })).Status);
        var status = await GetAsync("/api/status");
        var automation = status.GetProperty("automation");
        Assert.True(automation.GetProperty("auto_record").GetBoolean());
        Assert.False(automation.GetProperty("auto_broadcast").GetBoolean());
        Assert.False(automation.GetProperty("listening").GetBoolean());
        Assert.False(status.GetProperty("stream").GetProperty("requested").GetBoolean());
        Assert.Empty(status.GetProperty("titles").EnumerateArray());
    }

    [Fact]
    public async Task Processing_IsDrivenFromDashboard()
    {
        await StartServiceAsync("volume=1");
        async Task<string?> StateAsync() =>
            (await GetAsync("/api/status")).GetProperty("processing").GetProperty("state").GetString();
        Assert.Equal("disabled", await StateAsync());

        var enabled = await PostAsync("/api/processing", new { enabled = true });
        Assert.Equal(HttpStatusCode.OK, enabled.Status);
        Assert.True(enabled.Body.GetProperty("saved").GetBoolean());
        Assert.NotEqual("disabled", await StateAsync());
        await SoundUntilAsync(async () =>
        {
            if (_ffmpeg.Processors.TryPeek(out var processor))
            {
                await processor.EmitAsync(1);
            }

            return await StateAsync() == "active";
        });

        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/processing", new { enabled = false })).Status);
        Assert.Equal("disabled", await StateAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/api/processing", new { })).Status);
    }

    [Fact]
    public async Task Processing_WithoutPreset_IsRefused()
    {
        await StartServiceAsync();
        Assert.False((await GetAsync("/api/status")).GetProperty("processing").GetProperty("available").GetBoolean());
        var result = await PostAsync("/api/processing", new { enabled = true });
        Assert.Equal(HttpStatusCode.Conflict, result.Status);
        Assert.Equal("not_configured", result.Body.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/processing", new { enabled = false })).Status);
    }

    [Theory]
    [InlineData("/etc", "wav", "error", HttpStatusCode.Forbidden)]
    [InlineData("", "ogg", "error", HttpStatusCode.BadRequest)]
    [InlineData("", "1", "error", HttpStatusCode.BadRequest)]
    [InlineData("", "wav", "replace", HttpStatusCode.BadRequest)]
    public async Task Recording_InvalidRequest_IsRefused(
        string directory, string format, string collision, HttpStatusCode expected)
    {
        await StartServiceAsync();
        var result = await PostAsync("/api/recording/start", new { directory, format, collision });
        Assert.Equal(expected, result.Status);
    }

    [Fact]
    public async Task Folders_AreListedAndCreated_OnlyUnderAllowedRoots()
    {
        await StartServiceAsync();
        Directory.CreateDirectory(Path.Combine(_base, "emissions"));
        Directory.CreateDirectory(Path.Combine(_base, ".cache"));
        const string Route = "/api/filesystem/directories";

        var list = await GetAsync($"{Route}?path={Uri.EscapeDataString(_base)}");
        var names = list.GetProperty("directories").EnumerateArray().Select(d => d.GetProperty("name").GetString());
        Assert.Contains("emissions", names);
        Assert.DoesNotContain(".cache", names);
        Assert.Equal(JsonValueKind.Null, list.GetProperty("parent").ValueKind);
        Assert.True(list.GetProperty("writable").GetBoolean());

        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync($"{Route}?path=%2Fetc")).StatusCode);

        var created = await PostAsync(Route, new { parent = _base, name = "podcasts" });
        Assert.Equal(HttpStatusCode.Created, created.Status);
        Assert.True(Directory.Exists(Path.Combine(_base, "podcasts")));
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(Route, new { parent = _base, name = "podcasts" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(Route, new { parent = _base, name = "a/b" })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(Route, new { parent = "/etc", name = "x" })).Status);
    }

    private async Task<JsonElement[]> JournalAsync(string category) =>
        [.. (await GetAsync($"/api/journal?category={category}")).GetProperty("entries").EnumerateArray()];

    [Fact]
    public async Task Journal_RecordsAcceptedCommandsOnly()
    {
        await StartServiceAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync("/api/stream/start", new { })).Status);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/automation", new { auto_record = true })).Status);
        await SoundUntilAsync(async () => (await JournalAsync("settings")).Length > 0);
        Assert.Equal(
            "Automatisation : enregistrement automatique activé",
            (await JournalAsync("settings")).Single().GetProperty("message").GetString());
        Assert.DoesNotContain(await JournalAsync("stream"), e => e.GetProperty("message").GetString()!.Contains("demandé"));

        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync("/api/journal?day=..%2F..%2Fetc")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync("/api/journal?category=autre")).StatusCode);
        Assert.Empty((await GetAsync("/api/journal?day=2020-01-01")).GetProperty("entries").EnumerateArray());
    }

    [Fact]
    public async Task Service_ReplacesStaleSocket()
    {
        File.WriteAllText(Socket, "");
        await StartServiceAsync();
        Assert.True((await GetAsync("/api/status")).GetProperty("service").GetBoolean());
    }
}
