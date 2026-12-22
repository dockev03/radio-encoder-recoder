using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Automation;
using RadioEncoder.Core.Recording;
using RadioEncoder.Core.Streaming;
using RadioEncoder.Service;
using RadioEncoder.Service.Api;
using Xunit;

namespace RadioEncoder.Tests;

/// <summary>Service complet piloté par des webhooks, avec un FFmpeg simulé et un serveur local.</summary>
public sealed class AutomationTests : IAsyncLifetime
{
    private const string Token = "jeton-de-test-0123456789";

    private readonly string _base = Directory.CreateTempSubdirectory("auto-").FullName;
    private readonly FakeFfmpeg _ffmpeg = new();
    private readonly FakeIcecast _server = new();
    private readonly HttpClient _client = new();
    private readonly CancellationTokenSource _stopEmitting = new();
    private IHost? _host;
    private Task _emitting = Task.CompletedTask;

    private string Recordings => Path.Combine(_base, "recordings");

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _stopEmitting.CancelAsync();
        await _emitting;
        await StopHostAsync();
        _client.Dispose();
        _server.Dispose();
        _stopEmitting.Dispose();
        Directory.Delete(_base, recursive: true);
    }

    private T Get<T>() where T : notnull => _host!.Services.GetRequiredService<T>();

    private async Task StartAsync(params string[] extra)
    {
        var password = Path.Combine(_base, "password");
        var token = Path.Combine(_base, "token");
        File.WriteAllText(password, "demo\n");
        File.WriteAllText(token, Token + "\n");
        var builder = EncoderHost.CreateBuilder(
        [
            "--Capture:Source=test",
            "--Stream:Host=127.0.0.1",
            $"--Stream:Port={_server.Port}",
            "--Stream:Mount=/live",
            $"--Stream:PasswordFile={password}",
            "--Webhook:Url=http://127.0.0.1:0",
            $"--Webhook:TokenFile={token}",
            $"--Recording:Directory={Recordings}",
            $"--Recording:StateDirectory={Path.Combine(_base, "state")}",
            .. extra,
        ]);
        builder.Services.Replace(ServiceDescriptor.Singleton<IFfmpeg>(_ffmpeg));
        _host = builder.Build();
        await _host.StartAsync();
        if (_emitting.IsCompleted)
        {
            _emitting = EmitAsync(_stopEmitting.Token);
        }

        await Wait.UntilAsync(() => Get<EncoderStatus>().Capture.State == CaptureState.Running);
    }

    private async Task StopHostAsync()
    {
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
            _host = null;
        }
    }

    private async Task EmitAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            if (_ffmpeg.Captures.LastOrDefault() is { } capture)
            {
                try
                {
                    await capture.EmitAsync(1);
                }
                catch (InvalidOperationException)
                {
                    // Capture arrêtée entre-temps.
                }
            }

            await Task.Delay(5, CancellationToken.None);
        }
    }

    private async Task<HttpStatusCode> SendAsync(string body, string? token = Token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Get<WebhookServer>().Address + WebhookServer.Route)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await _client.SendAsync(request);
        return response.StatusCode;
    }

    private Task<HttpStatusCode> LiveAsync(bool live, DateTimeOffset? time = null) => SendAsync(
        $$"""{"event":"live.changed","live":"{{(live ? "true" : "false")}}","time":"{{time ?? DateTimeOffset.UtcNow:O}}"}""");

    private Task<HttpStatusCode> TrackAsync(string artist, string title) => SendAsync(
        $$"""{"event":"track.started","artist":"{{artist}}","title":"{{title}}","time":"{{DateTimeOffset.UtcNow:O}}"}""");

    private void Enable(bool broadcast = false, bool record = false) =>
        Get<AutomationSettings>().Update(_ => new(broadcast, record));

    [Theory]
    [InlineData(null)]
    [InlineData("mauvais-jeton-0123456789")]
    public async Task Webhook_WithoutValidToken_IsRefused(string? token)
    {
        await StartAsync();
        Enable(broadcast: true);

        Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync("""{"event":"live.changed","live":"true"}""", token));
        Assert.Null(Get<StreamSwitch>().Origin);
    }

    [Theory]
    [InlineData("pas du json")]
    [InlineData("[]")]
    [InlineData("""{"event":"live.changed","live":""}""")]
    [InlineData("""{"event":"track.started"}""")]
    public async Task Webhook_WithUnusableBody_IsRefused(string body)
    {
        await StartAsync();
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(body));
    }

    [Fact]
    public async Task Webhook_TooLarge_IsRefused()
    {
        await StartAsync();
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await SendAsync(new string('a', 20_000)));
    }

    [Fact]
    public async Task Webhook_IsClosed_WhenNotConfigured()
    {
        await StartAsync("--Webhook:Url=");
        Assert.Null(Get<WebhookServer>().Address);
    }

    [Fact]
    public async Task Live_DoesNothing_ByDefault()
    {
        await StartAsync();
        Assert.Equal(HttpStatusCode.OK, await LiveAsync(true));
        Assert.Null(Get<StreamSwitch>().Origin);
        Assert.Equal(RecordingState.Stopped, Get<Recorder>().Status.State);
    }

    [Fact]
    public async Task Live_StartsAndStopsBroadcastAndRecording()
    {
        await StartAsync();
        Enable(broadcast: true, record: true);
        var status = Get<EncoderStatus>();
        var recorder = Get<Recorder>();

        await LiveAsync(true);
        using var client = await _server.AcceptAsync(FakeIcecast.Accept);
        await Wait.UntilAsync(() => status.Stream.State == StreamState.Live);
        await Wait.UntilAsync(() => recorder.Status is { State: RecordingState.Recording, Automatic: true }
            && recorder.Status.Duration > TimeSpan.Zero);
        var file = recorder.Status.File!;
        await TrackAsync("=Artiste", "Un ; titre");

        await LiveAsync(false);
        await Wait.UntilAsync(() => status.Stream.State == StreamState.Stopped);
        await Wait.UntilAsync(() => recorder.Status.State == RecordingState.Stopped);
        Assert.True(File.Exists(file));
        var titles = File.ReadAllLines(Path.ChangeExtension(file, ".csv"));
        Assert.Equal("Position;Heure;Artiste;Titre", titles[0]);
        Assert.EndsWith(";'=Artiste;\"Un ; titre\"", Assert.Single(titles[1..]));
        Assert.Empty(Directory.GetDirectories(Recordings));
    }

    [Fact]
    public async Task LiveEnd_KeepsWhatWasStartedByHand()
    {
        await StartAsync();
        Enable(broadcast: true, record: true);
        var recorder = Get<Recorder>();
        Get<StreamCommands>().Start(StartOrigin.Manual);
        await recorder.StartRecordingAsync(new());

        await LiveAsync(true);
        await LiveAsync(false);
        await Task.Delay(200);

        Assert.Equal(StartOrigin.Manual, Get<StreamSwitch>().Origin);
        Assert.Equal(RecordingState.Recording, recorder.Status.State);
    }

    [Fact]
    public async Task OlderLiveEvent_IsIgnored()
    {
        await StartAsync();
        Enable(broadcast: true);
        var now = DateTimeOffset.UtcNow;

        await LiveAsync(false, now);
        await LiveAsync(true, now.AddSeconds(-2));

        Assert.Null(Get<StreamSwitch>().Origin);
    }

    [Fact]
    public async Task AfterRestart_LiveEnd_StopsWhatTheWebhookStarted()
    {
        await StartAsync();
        Enable(broadcast: true, record: true);
        await LiveAsync(true);
        await Wait.UntilAsync(() => Get<Recorder>().Status.Duration > TimeSpan.Zero);
        await StopHostAsync();

        await StartAsync();
        Assert.Equal(StartOrigin.Webhook, Get<StreamSwitch>().Origin);
        Assert.True(Get<Recorder>().Status.Automatic);
        await LiveAsync(false);

        Assert.Null(Get<StreamSwitch>().Origin);
        await Wait.UntilAsync(() => Get<Recorder>().Status.State == RecordingState.Stopped);
    }

    [Fact]
    public async Task Titles_AreListed_MostRecentFirst()
    {
        await StartAsync();
        await TrackAsync("A", "Premier");
        await TrackAsync("B", "Second");

        Assert.Equal(["Second", "Premier"], Get<TrackList>().Latest(10).Select(t => t.Title));
    }

    [Fact]
    public async Task ManualStart_WithoutConfiguration_ReportsWhatIsMissing()
    {
        await StartAsync("--Stream:Host=");

        Assert.NotEmpty(Get<StreamCommands>().Start(StartOrigin.Manual));
        Assert.Null(Get<StreamSwitch>().Origin);
    }

    [Fact]
    public async Task ManualStopThenStart_Broadcasts()
    {
        await StartAsync("--Stream:AutoStart=true");
        using (var first = await _server.AcceptAsync(FakeIcecast.Accept))
        {
            await Wait.UntilAsync(() => Get<EncoderStatus>().Stream.State == StreamState.Live);
            Get<StreamSwitch>().Stop();
            await Wait.UntilAsync(() => Get<EncoderStatus>().Stream.State == StreamState.Stopped);
        }

        Get<StreamCommands>().Start(StartOrigin.Manual);
        using var second = await _server.AcceptAsync(FakeIcecast.Accept);
        await Wait.UntilAsync(() => Get<EncoderStatus>().Stream.State == StreamState.Live);
    }
}
