using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RadioEncoder.Service;
using Xunit;

namespace RadioEncoder.Tests;

public class EncoderHostTests
{
    [Fact]
    public void CreateBuilder_BuildsHost()
    {
        using var host = EncoderHost.CreateBuilder([]).Build();
        Assert.NotNull(host.Services.GetRequiredService<IHostApplicationLifetime>());
    }
}
