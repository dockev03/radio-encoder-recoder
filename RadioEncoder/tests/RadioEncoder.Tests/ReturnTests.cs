using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RadioEncoder.Core.Alerts;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Streaming;
using RadioEncoder.Service;
using Xunit;

namespace RadioEncoder.Tests;

public sealed class ReturnTests : IAsyncLifetime
{
    private readonly FakeFfmpeg _ffmpeg = new();
    private IHost? _host;

    private ReturnStatus Returned => _host!.Services.GetRequiredService<ReturnStatus>();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }
    }

    [Fact]
    public async Task Stream_WithoutData_IsUnreachable()
    {
        await StartLiveAsync(TimeSpan.FromMilliseconds(100));
        await Wait.UntilAsync(() => Returned.Fault == ReturnFault.Unreachable);
    }

    [Fact]
    public async Task Stream_IsSilent_ThenHeardAgain()
    {
        await StartLiveAsync(TimeSpan.FromSeconds(5));
        await Wait.UntilAsync(() => !_ffmpeg.Listeners.IsEmpty);
        Assert.True(_ffmpeg.Listeners.TryPeek(out var listener));

        await WriteUntilAsync(listener, new byte[AudioFormat.ChunkBytes], ReturnFault.Silent);
        await WriteUntilAsync(listener, Signal.Sine(0.02, -6).Single(), ReturnFault.None);
    }

    private async Task StartLiveAsync(TimeSpan stall)
    {
        var builder = EncoderHost.CreateBuilder(
            ["--Alerts:ReturnUrl=http://radio.invalid/flux.mp3", "--Alerts:ReturnDelaySeconds=1"]);
        builder.Services.AddSingleton<IFfmpeg>(_ffmpeg);
        builder.Services.AddSingleton(new StreamTimings
        {
            AlertPoll = TimeSpan.FromMilliseconds(10),
            ReturnRetry = TimeSpan.FromMilliseconds(10),
            CaptureStall = stall,
        });
        _host = builder.Build();
        await _host.StartAsync();
        // Sans diffusion demandée, rien d'autre ne modifie cet état.
        _host.Services.GetRequiredService<EncoderStatus>().Stream = new(StreamState.Live);
    }

    private async Task WriteUntilAsync(FakeFfmpeg.FakeProcess listener, byte[] chunk, ReturnFault expected)
    {
        using var timeout = new CancellationTokenSource(Wait.Limit);
        while (Returned.Fault != expected)
        {
            await listener.WriteAsync(chunk).WaitAsync(timeout.Token);
            await Task.Delay(1, timeout.Token);
        }
    }
}
