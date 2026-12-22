using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using RadioEncoder.Core.Alerts;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Metering;
using RadioEncoder.Core.Standby;
using RadioEncoder.Core.Streaming;
using RadioEncoder.Service;
using Xunit;

namespace RadioEncoder.Tests;

/// <summary>Décisions du PC de secours, avec un délai de 15 s.</summary>
public sealed class StandbyTrackerTests
{
    private static readonly PrimaryReport Live = new(true, true);
    private static readonly PrimaryReport Failing = new(true, false);
    private static readonly PrimaryReport Stopped = new(false, false);

    private readonly StandbyTracker _tracker = new(TimeSpan.FromSeconds(15), armed: false);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Failure_TakesOver_AfterTheDelay(bool reachable)
    {
        var failure = reachable ? Failing : null;
        Assert.Equal(StandbyAction.None, At(0, Live));
        Assert.Equal(StandbyAction.None, At(10, failure));
        Assert.Equal(StandbyAction.None, At(24, failure));
        Assert.Equal(StandbyAction.TakeOver, At(25, failure));
    }

    [Fact]
    public void ShortCut_RestartsTheDelay()
    {
        At(0, Live);
        At(1, null);
        At(14, Live);
        Assert.Equal(StandbyAction.None, At(16, null));
        Assert.Equal(StandbyAction.None, At(30, null));
        Assert.Equal(StandbyAction.TakeOver, At(31, null));
    }

    [Fact]
    public void VoluntaryStop_NeverTakesOver_EvenIfThePrimaryIsThenSwitchedOff()
    {
        At(0, Live);
        At(1, Stopped);
        At(2, null);
        Assert.Equal(StandbyAction.None, At(100, null));
    }

    [Fact]
    public void UnknownPrimary_NeverTakesOver_UnlessArmedBeforeRestart()
    {
        At(0, null);
        Assert.Equal(StandbyAction.None, At(100, null));

        var restarted = new StandbyTracker(TimeSpan.FromSeconds(15), armed: true);
        restarted.Update(null, null, false, TimeSpan.Zero);
        Assert.Equal(StandbyAction.TakeOver, restarted.Update(null, null, false, TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public void PrimaryThatNeverGoesLive_IsReplaced()
    {
        At(0, Stopped);
        At(1, Failing);
        Assert.Equal(StandbyAction.TakeOver, At(16, Failing));
    }

    [Fact]
    public void Standby_KeepsTheAntenna_WhenThePrimaryReturns()
    {
        At(0, Live);
        At(100, Live, StartOrigin.Standby, localLive: true);
        Assert.Equal(StandbyAction.None, At(200, Live, StartOrigin.Standby, localLive: true));
        Assert.Equal(StandbyAction.None, At(300, Stopped, StartOrigin.Standby, localLive: true));
    }

    [Fact]
    public void LocalStop_LetsThePrimaryReturn_ThenProtectsItAgain()
    {
        At(0, Live);
        At(20, Failing, StartOrigin.Standby, localLive: true);
        At(21, Failing);
        Assert.False(_tracker.Armed);
        Assert.Equal(StandbyAction.None, At(100, Failing));

        At(101, Live);
        At(102, null);
        Assert.Equal(StandbyAction.TakeOver, At(117, null));
    }

    [Fact]
    public void Standby_GivesUp_IfThePrimaryReturnedFirst()
    {
        At(0, Live, StartOrigin.Standby);
        Assert.Equal(StandbyAction.None, At(14, Live, StartOrigin.Standby));
        Assert.Equal(StandbyAction.Release, At(15, Live, StartOrigin.Standby));

        // Nouvelle panne aussitôt après : cet abandon ne l'a pas suspendu.
        Assert.Equal(StandbyAction.None, At(16, null));
        Assert.Equal(StandbyAction.TakeOver, At(31, null));
    }

    [Fact]
    public void Alert_IsSent_WhenTheStandbyIsOnAir()
    {
        var tracker = new AlertTracker(TimeSpan.FromSeconds(30));
        var change = Assert.Single(tracker.Update(AudioAlerts.None, true, true, TimeSpan.Zero, standbyActive: true));
        Assert.Equal("standby_active", change.Code);
    }

    private StandbyAction At(int second, PrimaryReport? primary, StartOrigin? local = null, bool localLive = false) =>
        _tracker.Update(primary, local, localLive, TimeSpan.FromSeconds(second));
}

/// <summary>Service complet du PC de secours, face à un principal simulé.</summary>
public sealed class StandbyWorkerTests : IAsyncLifetime
{
    private const string Live = """{"requested":true,"stream":"live"}""";
    private const string Failing = """{"requested":true,"stream":"waiting_for_audio"}""";

    private readonly string _base = Directory.CreateTempSubdirectory("standby-").FullName;
    private readonly Primary _primary = new();
    private IHost? _host;

    private string ArmedFile => Path.Combine(_base, "standby.armed");

    private StreamSwitch Stream => _host!.Services.GetRequiredService<StreamSwitch>();

    private StandbyView? View => _host!.Services.GetRequiredService<StandbyStatus>().View;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }

        Directory.Delete(_base, recursive: true);
    }

    [Fact]
    public async Task Failure_StartsTheStream_AndManualStopSuspendsTheStandby()
    {
        await StartAsync();
        await Wait.UntilAsync(() => View is { Armed: true });
        Assert.True(File.Exists(ArmedFile));
        Assert.Equal("http://principal:8081/health", _primary.Addresses.First());

        // Un code 503 accompagne la perte de la carte son : l'état reste lisible.
        _primary.Answer = (HttpStatusCode.ServiceUnavailable, Failing);
        await Wait.UntilAsync(() => Stream.Origin == StartOrigin.Standby);

        await Task.Delay(100);
        Stream.Stop();
        await Wait.UntilAsync(() => View is { Armed: false });
        Assert.False(File.Exists(ArmedFile));
        Assert.Null(Stream.Origin);
    }

    [Theory]
    [InlineData("""{"requested":null,"stream":null}""")]
    [InlineData("""{"stream":"live"}""")]
    [InlineData("<html>")]
    [InlineData("[]")]
    [InlineData(null)]
    public async Task UnreadableAnswer_MeansUnreachable(string? body)
    {
        _primary.Answer = (HttpStatusCode.OK, body);
        await StartAsync();
        await Wait.UntilAsync(() => View is not null);
        Assert.Null(View!.Primary);
        Assert.False(View.Armed);
    }

    [Theory]
    [InlineData("principal:8081", "15", "false")]
    [InlineData("http://principal:8081", "1", "false")]
    [InlineData("http://principal:8081", "15", "true")]
    public async Task InvalidSettings_PreventStartup(string url, string delay, string autoStart)
    {
        using var host = Build(url, delay, autoStart);
        await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
    }

    private async Task StartAsync()
    {
        _host = Build("http://principal:8081/", "5", "false");
        await _host.StartAsync();
    }

    private IHost Build(string url, string delay, string autoStart)
    {
        var builder = EncoderHost.CreateBuilder([]);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Capture:Source"] = "test",
            ["Recording:StateDirectory"] = _base,
            ["Standby:PrimaryUrl"] = url,
            ["Standby:DelaySeconds"] = delay,
            ["Stream:AutoStart"] = autoStart,
            ["Stream:Host"] = "127.0.0.1",
            ["Stream:PasswordFile"] = Path.Combine(_base, "absent"),
        });
        builder.Services.AddSingleton<IFfmpeg>(new FakeFfmpeg());
        builder.Services.AddSingleton<HttpMessageHandler>(_primary);
        builder.Services.AddSingleton(new StreamTimings { StandbyPoll = TimeSpan.FromMilliseconds(10) });
        return builder.Build();
    }

    /// <summary>Corps null : connexion refusée.</summary>
    private sealed class Primary : HttpMessageHandler
    {
        private volatile object _answer = (HttpStatusCode.OK, (string?)Live);

        public ConcurrentQueue<string> Addresses { get; } = new();

        public (HttpStatusCode Status, string? Body) Answer
        {
            set => _answer = value;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Addresses.Enqueue(request.RequestUri!.ToString());
            var (status, body) = ((HttpStatusCode, string?))_answer;
            return body is null
                ? Task.FromException<HttpResponseMessage>(new HttpRequestException("refusé"))
                : Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
}
