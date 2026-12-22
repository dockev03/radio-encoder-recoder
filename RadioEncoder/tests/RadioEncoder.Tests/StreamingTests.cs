using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Streaming;
using RadioEncoder.Service;
using Xunit;

namespace RadioEncoder.Tests;

/// <summary>Service complet, avec un FFmpeg simulé et un serveur local.</summary>
public sealed class StreamingTests : IAsyncLifetime
{
    private const string Password = "s3cret:é";

    private readonly string _passwordFile = Path.GetTempFileName();
    private readonly FakeIcecast _server = new();
    private readonly FakeFfmpeg _ffmpeg = new();
    private readonly LogCollector _logs = new();
    private readonly CancellationTokenSource _stopEmitting = new();
    private IHost? _host;
    private Task _emitting = Task.CompletedTask;
    private volatile byte _sound = 1;
    private volatile bool _muted;

    public Task InitializeAsync() => File.WriteAllTextAsync(_passwordFile, Password + "\n");

    public async Task DisposeAsync()
    {
        await _stopEmitting.CancelAsync();
        await _emitting;
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }

        _server.Dispose();
        _stopEmitting.Dispose();
        File.Delete(_passwordFile);
    }

    [Fact]
    public async Task Streams_WithExpectedRequest()
    {
        var status = await StartAsync();
        using var client = await _server.AcceptAsync(FakeIcecast.Accept);

        Assert.StartsWith("PUT /live HTTP/1.1\r\n", client.Request);
        Assert.Contains("Content-Type: audio/mpeg\r\n", client.Request);
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes("source:" + Password));
        Assert.Contains($"Authorization: Basic {credentials}\r\n", client.Request);

        Assert.Equal(1, await client.ReadByteAsync());
        await Wait.UntilAsync(() => status.Stream.State == StreamState.Live);
        Assert.Equal(CaptureState.Running, status.Capture.State);
    }

    [Fact]
    public async Task NetworkCut_Reconnects_InLive_WithoutRestartingCapture()
    {
        TaskCompletionSource retryReached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var status = await StartAsync(new StreamTimings
        {
            StreamRetry = (_, _) =>
            {
                retryReached.TrySetResult();
                return TimeSpan.FromMilliseconds(200);
            },
        });
        using (var first = await _server.AcceptAsync(FakeIcecast.Accept))
        {
            Assert.Equal(1, await first.ReadByteAsync());
        }

        await retryReached.Task.WaitAsync(Wait.Limit);
        _sound = 2;
        using var second = await _server.AcceptAsync(FakeIcecast.Accept);

        Assert.Equal(2, await second.ReadByteAsync());
        await Wait.UntilAsync(() => status.Stream is { State: StreamState.Live, Error: null });
        Assert.Single(_ffmpeg.Captures);
    }

    [Fact]
    public async Task AudioPendingDuringConnection_IsNotReplayed()
    {
        await StartAsync();
        var hub = _host!.Services.GetRequiredService<AntennaHub>();
        using var probe = hub.Subscribe(1000);
        using var client = await _server.AcceptAsync(response: null);

        // Du son s'accumule pendant que le serveur tarde à répondre.
        await WaitForSoundAsync(probe, 1);
        _sound = 2;
        await WaitForSoundAsync(probe, 2);
        await client.RespondAsync(FakeIcecast.Accept);

        Assert.Equal(2, await client.ReadByteAsync());
    }

    [Theory]
    [InlineData(401, "")]
    [InlineData(403, "")]
    [InlineData(403, FakeIcecast.Accept)]
    public async Task Rejection_IsReported_ThenRetried(int code, string before)
    {
        var errors = new ConcurrentQueue<Exception>();
        var status = await StartAsync(new StreamTimings
        {
            StreamRetry = (e, _) =>
            {
                errors.Enqueue(e);
                return TimeSpan.FromMilliseconds(200);
            },
        });
        using var refused = await _server.AcceptAsync($"{before}HTTP/1.0 {code} Non\r\n\r\n");
        await Wait.UntilAsync(() => status.Stream.State == StreamState.Reconnecting);
        Assert.Contains($"({code})", status.Stream.Error);

        using var accepted = await _server.AcceptAsync("HTTP/1.0 200 OK\r\n\r\n");
        await Wait.UntilAsync(() => status.Stream.State == StreamState.Live);
        Assert.Equal(code, Assert.IsType<IcecastRejectedException>(Assert.Single(errors)).StatusCode);
        Assert.DoesNotContain(_logs.Messages, m => m.Contains(Password));
    }

    [Fact]
    public async Task LateRejection_IsNotMistakenForNetworkFailure()
    {
        var errors = new ConcurrentQueue<Exception>();
        await StartAsync(new StreamTimings
        {
            StreamRetry = (e, _) =>
            {
                errors.Enqueue(e);
                return TimeSpan.Zero;
            },
        });
        using var refused = await _server.AcceptAsync(FakeIcecast.Accept);
        await refused.ReadByteAsync();
        await refused.RespondAsync("HTTP/1.0 403 Mountpoint already taken\r\n\r\n");
        using var next = await _server.AcceptAsync(FakeIcecast.Accept);
        Assert.Equal(403, Assert.IsType<IcecastRejectedException>(errors.First()).StatusCode);
    }

    [Fact]
    public async Task AcceptedThenClosed_IsReported()
    {
        var status = await StartAsync(new StreamTimings { StreamRetry = (_, _) => TimeSpan.FromMinutes(1) });
        using (await _server.AcceptAsync("HTTP/1.1 200 OK\r\n\r\n"))
        {
        }

        await Wait.UntilAsync(() => status.Stream.State == StreamState.Reconnecting);
        Assert.NotNull(status.Stream.Error);
    }

    [Fact]
    public async Task FrozenServer_IsDetected()
    {
        var errors = new ConcurrentQueue<Exception>();
        await StartAsync(new StreamTimings
        {
            SendStall = TimeSpan.FromMilliseconds(300),
            StreamRetry = (e, _) =>
            {
                errors.Enqueue(e);
                return TimeSpan.Zero;
            },
        });
        using var frozen = await _server.AcceptAsync(FakeIcecast.Accept);
        using var next = await _server.AcceptAsync(FakeIcecast.Accept);
        Assert.Contains("ne reçoit plus", Assert.IsType<TimeoutException>(errors.First()).Message);
    }

    [Fact]
    public async Task SilentServer_TimesOut()
    {
        var status = await StartAsync(new StreamTimings
        {
            Connect = TimeSpan.FromMilliseconds(300),
            StreamRetry = (_, _) => TimeSpan.FromMinutes(1),
        });
        using var client = await _server.AcceptAsync(response: null);
        await Wait.UntilAsync(() => status.Stream.State == StreamState.Reconnecting);
        Assert.Contains("ne répond pas", status.Stream.Error);
    }

    [Fact]
    public async Task UnpluggedCard_IsDistinctFromNetworkFailure_ThenRecovers()
    {
        var status = await StartAsync(new StreamTimings
        {
            AudioLoss = TimeSpan.FromMilliseconds(500),
            CaptureRetry = _ => TimeSpan.FromMilliseconds(50),
            StreamRetry = (_, _) => throw new InvalidOperationException("Pas une panne réseau."),
        });
        using var first = await _server.AcceptAsync(FakeIcecast.Accept);
        await first.ReadByteAsync();

        _muted = true;
        var unplugged = _ffmpeg.Captures.Last();
        unplugged.LastError = "No such device";
        unplugged.Kill();
        await Wait.UntilAsync(() => status.Stream.State == StreamState.WaitingForAudio);
        Assert.Contains(_logs.Messages, m => m.Contains("Capture perdue : No such device"));
        Assert.True(unplugged.Disposed);

        _muted = false;
        using var second = await _server.AcceptAsync(FakeIcecast.Accept);
        await Wait.UntilAsync(() => status.Stream.State == StreamState.Live);
        Assert.Equal(CaptureState.Running, status.Capture.State);
    }

    [Fact]
    public async Task SilentCapture_IsRestarted()
    {
        _muted = true;
        await StartAsync(new StreamTimings
        {
            CaptureStall = TimeSpan.FromMilliseconds(100),
            CaptureRetry = _ => TimeSpan.Zero,
        });
        await Wait.UntilAsync(() => _ffmpeg.Captures.Count >= 3);
        Assert.Contains(_logs.Messages, m => m.Contains("n'envoie plus de données"));
    }

    [Fact]
    public async Task EncoderCrash_Reconnects()
    {
        await StartAsync();
        using var first = await _server.AcceptAsync(FakeIcecast.Accept);
        await first.ReadByteAsync();
        _ffmpeg.Encoders.Single().Kill();
        using var second = await _server.AcceptAsync(FakeIcecast.Accept);
        await second.ReadByteAsync();
        Assert.True(_ffmpeg.Encoders.First().Disposed);
    }

    [Fact]
    public async Task Stop_ReleasesEverything()
    {
        var status = await StartAsync();
        using var client = await _server.AcceptAsync(FakeIcecast.Accept);
        await client.ReadByteAsync();
        await _host!.StopAsync().WaitAsync(Wait.Limit);
        Assert.Equal(StreamState.Stopped, status.Stream.State);
        Assert.Equal(CaptureState.Stopped, status.Capture.State);
        Assert.All(_ffmpeg.Captures.Concat(_ffmpeg.Encoders), p => Assert.True(p.Disposed));
    }

    private async Task<EncoderStatus> StartAsync(StreamTimings? timings = null)
    {
        var builder = EncoderHost.CreateBuilder(
        [
            "--Capture:Source=test",
            "--Stream:AutoStart=true",
            "--Stream:Host=127.0.0.1",
            $"--Stream:Port={_server.Port}",
            "--Stream:Mount=/live",
            $"--Stream:PasswordFile={_passwordFile}",
        ]);
        builder.Services.AddSingleton<IFfmpeg>(_ffmpeg);
        builder.Services.AddSingleton(timings ?? new StreamTimings { StreamRetry = (_, _) => TimeSpan.Zero });
        builder.Logging.ClearProviders().AddProvider(_logs);
        _host = builder.Build();
        await _host.StartAsync();
        _emitting = EmitAsync(_stopEmitting.Token);
        return _host.Services.GetRequiredService<EncoderStatus>();
    }

    private async Task EmitAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            if (!_muted && _ffmpeg.Captures.LastOrDefault() is { } capture)
            {
                try
                {
                    await capture.EmitAsync(_sound);
                }
                catch (InvalidOperationException)
                {
                    // Capture arrêtée entre-temps.
                }
            }

            await Task.Delay(1, CancellationToken.None);
        }
    }

    private static async Task WaitForSoundAsync(AudioHub.Subscription probe, byte value)
    {
        using var timeout = new CancellationTokenSource(Wait.Limit);
        while ((await probe.Reader.ReadAsync(timeout.Token)).Span[0] != value)
        {
        }
    }

    private sealed class LogCollector : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Enqueue(formatter(state, exception));

        public void Dispose()
        {
        }
    }
}
