using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using RadioEncoder.Core.Alerts;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Metering;
using RadioEncoder.Core.Streaming;
using RadioEncoder.Service;
using Xunit;

namespace RadioEncoder.Tests;

public sealed class AlertTests
{
    [Fact]
    public void StreamDown_IsReportedAfterTheDelay_ThenCleared()
    {
        var tracker = new AlertTracker(TimeSpan.FromSeconds(30));
        IReadOnlyList<AlertChange> At(int second, bool live) =>
            tracker.Update(AudioAlerts.None, true, live, TimeSpan.FromSeconds(second));

        Assert.Empty(At(0, false));
        Assert.Empty(At(29, false));
        Assert.Equal(new AlertChange("stream_down", "diffusion coupée", true), Assert.Single(At(30, false)));
        Assert.Empty(At(31, false));
        Assert.False(Assert.Single(At(32, true)).Active);
    }

    [Fact]
    public void AudioAlert_IsKept_WhileNoSoundIsReceived()
    {
        var tracker = new AlertTracker(TimeSpan.FromSeconds(30));
        IReadOnlyList<AlertChange> Update(AudioAlerts? audio) => tracker.Update(audio, false, false, TimeSpan.Zero);

        Assert.Equal("silence", Assert.Single(Update(AudioAlerts.Silence)).Code);
        Assert.Empty(Update(null));
        Assert.False(Assert.Single(Update(AudioAlerts.None)).Active);
    }

    [Fact]
    public void ReturnAlert_IsKept_UntilTheStreamIsStopped()
    {
        var tracker = new AlertTracker(TimeSpan.FromSeconds(30));
        IReadOnlyList<AlertChange> Update(bool requested, ReturnFault? fault) =>
            tracker.Update(AudioAlerts.None, requested, true, TimeSpan.Zero, fault);

        Assert.Equal("return_silent", Assert.Single(Update(true, ReturnFault.Silent)).Code);
        Assert.Empty(Update(true, null));
        Assert.False(Assert.Single(Update(false, null)).Active);
    }

    [Fact]
    public void BackupFile_IsReported_WhenOnAirAndWhenUnusable()
    {
        var tracker = new AlertTracker(TimeSpan.FromSeconds(30));
        IReadOnlyList<AlertChange> Update(bool active, bool failed) => tracker.Update(
            AudioAlerts.None, true, true, TimeSpan.Zero, backupActive: active, backupFailed: failed);

        Assert.Equal("backup_active", Assert.Single(Update(true, false)).Code);
        Assert.Equal(
            [("backup_active", false), ("backup_failed", true)],
            Update(false, true).Select(c => (c.Code, c.Active)));
    }

    [Fact]
    public async Task Silence_IsPostedToTheWebhook_AfterARetry()
    {
        var urlFile = Path.GetTempFileName();
        await File.WriteAllTextAsync(urlFile, "http://alertes.invalid/hook\n");
        var handler = new Handler();
        var builder = EncoderHost.CreateBuilder(
            [$"--Alerts:WebhookUrlFile={urlFile}", "--Meter:SilenceSeconds=1"]);
        builder.Services.AddSingleton<IFfmpeg>(new FakeFfmpeg());
        builder.Services.AddSingleton<HttpMessageHandler>(handler);
        builder.Services.AddSingleton(new StreamTimings
        {
            AlertPoll = TimeSpan.FromMilliseconds(10),
            AlertRetry = TimeSpan.Zero,
        });
        using var host = builder.Build();
        try
        {
            await host.StartAsync();
            var hub = host.Services.GetRequiredService<AudioHub>();
            var silence = new byte[AudioFormat.ChunkBytes];
            await Wait.UntilAsync(() =>
            {
                hub.Publish(silence);
                return handler.Bodies.Count >= 2;
            });

            Assert.All(handler.Bodies.Take(2), body => Assert.Contains("\"alert\":\"silence\"", body));
        }
        finally
        {
            await host.StopAsync();
            File.Delete(urlFile);
        }
    }

    /// <summary>Refuse le premier envoi.</summary>
    private sealed class Handler : HttpMessageHandler
    {
        public ConcurrentQueue<string> Bodies { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Enqueue(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new(Bodies.Count == 1 ? HttpStatusCode.InternalServerError : HttpStatusCode.OK);
        }
    }

    [Fact]
    public void LegalRecordingFault_IsRaised_ThenCleared()
    {
        var tracker = new AlertTracker(TimeSpan.FromSeconds(30));
        IReadOnlyList<AlertChange> Update(bool failed) =>
            tracker.Update(AudioAlerts.None, false, false, TimeSpan.Zero, legalFailed: failed);

        Assert.Equal("legal_failed", Assert.Single(Update(true)).Code);
        Assert.False(Assert.Single(Update(false)).Active);
    }
}
