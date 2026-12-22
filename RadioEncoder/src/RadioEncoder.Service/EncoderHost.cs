namespace RadioEncoder.Service;

public static class EncoderHost
{
    public static HostApplicationBuilder CreateBuilder(string[] args) =>
        Host.CreateApplicationBuilder(args);
}
