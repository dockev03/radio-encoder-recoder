using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RadioEncoder.Web;
using RadioEncoder.Web.Accounts;
using Xunit;

namespace RadioEncoder.Tests;

/// <summary>Comptes et droits du dashboard, sans le service : une commande permise répond 503.</summary>
public sealed partial class AccountTests : IAsyncLifetime
{
    private const string Pin = "482915";
    private const string OtherPin = "730164";

    private readonly string _base = Directory.CreateTempSubdirectory("accounts-").FullName;
    private readonly ManualTime _time = new();
    private readonly SetupLog _log = new();
    private readonly List<HttpClient> _clients = [];
    private WebApplication? _dashboard;

    private AccountStore Accounts => _dashboard!.Services.GetRequiredService<AccountStore>();

    private string AccountFile => Path.Combine(_base, "accounts.json");

    public async Task InitializeAsync()
    {
        _dashboard = Create();
        await _dashboard.StartAsync();
    }

    public async Task DisposeAsync()
    {
        _clients.ForEach(c => c.Dispose());
        await _dashboard!.DisposeAsync();
        Directory.Delete(_base, recursive: true);
    }

    private WebApplication Create() => DashboardHost.Create(
        ["--urls=http://127.0.0.1:0", $"--Dashboard:Socket={Path.Combine(_base, "api.sock")}", $"--Dashboard:DataDirectory={_base}"],
        builder =>
        {
            builder.Services.AddSingleton<TimeProvider>(_time);
            builder.Logging.AddProvider(_log);
        });

    /// <summary>Un navigateur : ses propres cookies.</summary>
    private HttpClient Browser()
    {
        var client = new HttpClient { BaseAddress = new(_dashboard!.Urls.First()) };
        _clients.Add(client);
        return client;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(HttpClient client, string path, object body)
    {
        using var response = await client.PostAsJsonAsync(path, body);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>());
    }

    private static async Task<HttpStatusCode> UnlockAsync(HttpClient client, Account account, string pin = Pin) =>
        (await PostAsync(client, "/api/session/unlock", new { id = account.Id, pin })).Status;

    private async Task<HttpClient> UnlockedAsync(Role role)
    {
        var client = Browser();
        Assert.Equal(HttpStatusCode.OK, await UnlockAsync(client, Accounts.Create(role.ToString(), role, Pin)));
        return client;
    }

    private static async Task<string?> UserAsync(HttpClient client)
    {
        var user = (await client.GetFromJsonAsync<JsonElement>("/api/status")).GetProperty("user");
        return user.ValueKind == JsonValueKind.Null ? null : user.GetProperty("name").GetString();
    }

    // --- Codes ---

    [Theory]
    [InlineData("000000", true)]
    [InlineData("123456", true)]
    [InlineData("890123", true)]
    [InlineData("654321", true)]
    [InlineData("121212", true)]
    [InlineData("123123", true)]
    [InlineData("112233", true)]
    [InlineData("482915", false)]
    [InlineData("135790", false)]
    public void SimplePins_AreDetected(string pin, bool simple) => Assert.Equal(simple, PinCode.IsTooSimple(pin));

    [Theory]
    [InlineData(null)]
    [InlineData("48291")]
    [InlineData("4829155")]
    [InlineData("48291a")]
    [InlineData("٤٨٢٩١٥")]
    [InlineData("111111")]
    public void Create_RefusesBadPin(string? pin)
    {
        Assert.Throws<AccountException>(() => Accounts.Create("Zoé", Role.Admin, pin));
        Assert.Empty(Accounts.All);
    }

    // --- Droits ---

    [Theory]
    [InlineData("/api/recording/start", Role.Operator)]
    [InlineData("/api/recording/pause", Role.Operator)]
    [InlineData("/api/recording/resume", Role.Operator)]
    [InlineData("/api/recording/stop", Role.Operator)]
    [InlineData("/api/stream/start", Role.Operator)]
    [InlineData("/api/stream/stop", Role.Operator)]
    [InlineData("/api/processing", Role.Operator)]
    [InlineData("/api/filesystem/directories", Role.Operator)]
    [InlineData("/api/automation", Role.Admin)]
    public async Task Commands_NeedTheirRole(string path, Role required)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(Browser(), path, new { })).Status);
        foreach (var role in Enum.GetValues<Role>())
        {
            var result = await PostAsync(await UnlockedAsync(role), path, new { });
            Assert.Equal(role >= required ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.Forbidden, result.Status);
        }
    }

    [Theory]
    [InlineData("/api/journal", Role.Admin, HttpStatusCode.ServiceUnavailable)]
    [InlineData("/api/accounts", Role.Admin, HttpStatusCode.OK)]
    [InlineData("/api/filesystem/directories", Role.Operator, HttpStatusCode.ServiceUnavailable)]
    public async Task ReservedReads_NeedTheirRole(string path, Role required, HttpStatusCode allowed)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Browser().GetAsync(path)).StatusCode);
        foreach (var role in Enum.GetValues<Role>())
        {
            var status = (await (await UnlockedAsync(role)).GetAsync(path)).StatusCode;
            Assert.Equal(role >= required ? allowed : HttpStatusCode.Forbidden, status);
        }
    }

    [Fact]
    public void EveryCommand_DeclaresItsAccess()
    {
        var commands = ((IEndpointRouteBuilder)_dashboard!).DataSources.SelectMany(s => s.Endpoints)
            .Where(e => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("GET") != true).ToArray();
        Assert.NotEmpty(commands);
        Assert.All(commands, c => Assert.NotNull(c.Metadata.GetMetadata<Access>()));
        Assert.Equal(
            ["/api/session/lock", "/api/session/unlock", "/api/setup"],
            commands.Where(c => c.Metadata.GetMetadata<Access>()!.Role is null)
                .Select(c => ((RouteEndpoint)c).RoutePattern.RawText).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task WithoutSession_DashboardIsVisible_ButShowsOnlyNames()
    {
        Accounts.Create("Zoé", Role.Admin, Pin);
        var client = Browser();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/static/accounts.js")).StatusCode);
        Assert.Null(await UserAsync(client));

        var session = await client.GetFromJsonAsync<JsonElement>("/api/session");
        Assert.False(session.GetProperty("setup_required").GetBoolean());
        var account = session.GetProperty("accounts").EnumerateArray().Single();
        Assert.Equal(["id", "name"], account.EnumerateObject().Select(p => p.Name));
    }

    // --- Sessions ---

    [Fact]
    public async Task Session_LocksAfter15IdleMinutes_DespitePolling()
    {
        var client = await UnlockedAsync(Role.Viewer);
        _time.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, "/api/session/activity", new { })).Status);
        _time.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal("Viewer", await UserAsync(client));
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(await UserAsync(client));
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(client, "/api/session/activity", new { })).Status);
    }

    [Fact]
    public async Task Cookie_IsProtected_AndUselessAfterLock()
    {
        var account = Accounts.Create("Zoé", Role.Admin, Pin);
        using var client = new HttpClient(new HttpClientHandler { UseCookies = false }) { BaseAddress = new(_dashboard!.Urls.First()) };
        using var response = await client.PostAsJsonAsync("/api/session/unlock", new { id = account.Id, pin = Pin });
        var cookie = response.Headers.GetValues("Set-Cookie").Single();
        Assert.Contains("httponly", cookie);
        Assert.Contains("samesite=strict", cookie);

        client.DefaultRequestHeaders.Add("Cookie", cookie.Split(';')[0]);
        Assert.Equal("Zoé", await UserAsync(client));
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, "/api/session/lock", new { })).Status);
        Assert.Null(await UserAsync(client));
    }

    [Fact]
    public async Task WrongPins_BlockTheAccount_LongerEachTime()
    {
        var account = Accounts.Create("Zoé", Role.Admin, Pin);
        var other = Accounts.Create("Max", Role.Viewer, Pin);
        var client = Browser();
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await UnlockAsync(client, account, OtherPin));
        }

        // Même le bon code, même depuis un autre poste.
        Assert.Equal(HttpStatusCode.TooManyRequests, await UnlockAsync(Browser(), account));
        Assert.Equal(HttpStatusCode.OK, await UnlockAsync(Browser(), other));

        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(HttpStatusCode.Unauthorized, await UnlockAsync(client, account, OtherPin));
        _time.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(HttpStatusCode.TooManyRequests, await UnlockAsync(client, account));
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.OK, await UnlockAsync(client, account));
        Assert.Equal(HttpStatusCode.Unauthorized, await UnlockAsync(client, account, OtherPin));
        Assert.Equal(HttpStatusCode.OK, await UnlockAsync(client, account));
    }

    [Fact]
    public void Block_NeverExceeds15Minutes()
    {
        var limiter = new AttemptLimiter(_time);
        for (var i = 0; i < 50; i++)
        {
            Assert.Null(limiter.TryBegin("x"));
            _time.Advance(TimeSpan.FromMinutes(15));
        }

        Assert.Null(limiter.TryBegin("x"));
        Assert.Equal(TimeSpan.FromMinutes(15), limiter.TryBegin("x"));
    }

    // --- Premier lancement ---

    [Fact]
    public async Task Setup_NeedsTheLoggedCode_AndWorksOnce()
    {
        var client = Browser();
        Assert.True((await client.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("setup_required").GetBoolean());
        var code = _log.Codes.Single();
        var wrong = code == OtherPin ? Pin : OtherPin;

        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(client, "/api/setup", new { code = wrong, name = "Zoé", pin = Pin })).Status);
        var simple = await PostAsync(client, "/api/setup", new { code, name = "Zoé", pin = "123456" });
        Assert.Equal("simple_pin", simple.Body.GetProperty("error").GetString());

        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, "/api/setup", new { code, name = "Zoé", pin = Pin })).Status);
        Assert.Equal("Zoé", await UserAsync(client));
        Assert.Equal(Role.Admin, Accounts.All.Single().Role);
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(Browser(), "/api/setup", new { code, name = "Max", pin = Pin })).Status);
    }

    [Fact]
    public async Task Setup_LimitsAttempts()
    {
        var client = Browser();
        var wrong = _log.Codes.Single() == OtherPin ? Pin : OtherPin;
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(client, "/api/setup", new { code = wrong })).Status);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await PostAsync(client, "/api/setup", new { code = wrong })).Status);
    }

    // --- Gestion ---

    [Fact]
    public async Task Admin_ManagesAccounts_AndChangesApplyAtOnce()
    {
        var admin = await UnlockedAsync(Role.Admin);
        var created = await PostAsync(admin, "/api/accounts", new { name = " Studio ", role = "operator", pin = OtherPin });
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var studio = Accounts.All.Single(a => a.Name == "Studio");
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(admin, "/api/accounts", new { name = "studio", role = "viewer", pin = Pin })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(admin, "/api/accounts", new { name = "Max", role = "2", pin = Pin })).Status);

        var client = Browser();
        Assert.Equal(HttpStatusCode.OK, await UnlockAsync(client, studio, OtherPin));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await PostAsync(client, "/api/stream/stop", new { })).Status);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(admin, $"/api/accounts/{studio.Id}/role", new { role = "viewer" })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(client, "/api/stream/stop", new { })).Status);

        Assert.Equal(HttpStatusCode.OK, (await PostAsync(admin, $"/api/accounts/{studio.Id}/pin", new { pin = Pin })).Status);
        Assert.Null(await UserAsync(client));
        Assert.Equal(HttpStatusCode.Unauthorized, await UnlockAsync(client, studio, OtherPin));
        Assert.Equal(HttpStatusCode.OK, await UnlockAsync(client, studio));

        Assert.Equal(HttpStatusCode.OK, (await PostAsync(admin, $"/api/accounts/{studio.Id}/delete", new { })).Status);
        Assert.Null(await UserAsync(client));
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(admin, $"/api/accounts/{studio.Id}/delete", new { })).Status);
    }

    [Fact]
    public async Task LastAdmin_IsKept()
    {
        var admin = await UnlockedAsync(Role.Admin);
        var id = Accounts.All.Single().Id;
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(admin, $"/api/accounts/{id}/delete", new { })).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(admin, $"/api/accounts/{id}/role", new { role = "viewer" })).Status);
        Assert.Equal(Role.Admin, Accounts.All.Single().Role);
    }

    // --- Fichier ---

    [Fact]
    public void Accounts_SurviveRestart_WithoutPinInClear()
    {
        var account = Accounts.Create("Zoé", Role.Operator, Pin);
        Assert.DoesNotContain(Pin, File.ReadAllText(AccountFile));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(AccountFile));
        }

        var reread = new AccountStore(Options.Create(new DashboardOptions { DataDirectory = _base })).All.Single();
        Assert.Equal((account.Id, "Zoé", Role.Operator), (reread.Id, reread.Name, reread.Role));
        Assert.True(PinCode.Matches(reread, Pin));
        Assert.False(PinCode.Matches(reread, OtherPin));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[{")]
    public void UnreadableFile_PreventsStart_InsteadOfReopeningSetup(string content)
    {
        File.WriteAllText(AccountFile, content);
        Assert.Throws<InvalidOperationException>(() => Create());
    }

    private sealed class ManualTime : TimeProvider
    {
        private long _ticks = TimeSpan.TicksPerDay;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Read(ref _ticks);

        public void Advance(TimeSpan duration) => Interlocked.Add(ref _ticks, duration.Ticks);
    }

    /// <summary>Retient le code d'installation écrit dans les logs.</summary>
    private sealed partial class SetupLog : ILoggerProvider, ILogger
    {
        public List<string> Codes { get; } = [];

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (Code().Match(formatter(state, exception)) is { Success: true } match)
            {
                lock (Codes)
                {
                    Codes.Add(match.Groups[1].Value);
                }
            }
        }

        public void Dispose()
        {
        }

        [GeneratedRegex(@"code d'installation (\d{6})")]
        private static partial Regex Code();
    }
}
