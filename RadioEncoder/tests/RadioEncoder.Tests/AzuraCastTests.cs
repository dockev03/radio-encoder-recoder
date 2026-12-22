using System.Net;
using Microsoft.Extensions.Options;
using RadioEncoder.Web;
using Xunit;

namespace RadioEncoder.Tests;

public sealed class AzuraCastTests
{
    private static AzuraCastClient Client(Handler handler, string url = "https://radio.example.org") => new(
        Options.Create(new AzuraCastOptions { Url = url, Station = "ma_station" }), new Clock(), handler);

    [Fact]
    public async Task Listeners_AndNextShow_AreReadOnce()
    {
        var handler = new Handler();
        using var client = Client(handler);

        var status = await client.ReadAsync();
        await client.ReadAsync();

        Assert.Equal(new AzuraCastStatus(true, true, 12, new NextShow("Matinale", 60)), status);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("https://radio.example.org/api/nowplaying/ma_station", handler.Requests);
    }

    [Fact]
    public async Task Failure_IsReportedAsUnavailable()
    {
        using var client = Client(new Handler { Status = HttpStatusCode.InternalServerError });
        Assert.Equal(new AzuraCastStatus(true, false, null, null), await client.ReadAsync());
    }

    [Fact]
    public async Task WithoutAddress_NothingIsRequested()
    {
        var handler = new Handler();
        using var client = Client(handler, url: "");
        Assert.False((await client.ReadAsync()).Configured);
        Assert.Empty(handler.Requests);
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(1_000);
    }

    private sealed class Handler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Requests.Add(url);
            var body = url.Contains("schedule")
                ? """
                  [{"name":"En cours","start_timestamp":900},{"name":"Soir","start_timestamp":5000},
                   {"name":"Matinale","start_timestamp":1060}]
                  """
                : """{"listeners":{"total":12}}""";
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(body) });
        }
    }
}
