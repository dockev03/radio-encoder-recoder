using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace RadioEncoder.Web;

public sealed record SystemStatus(double? Cpu, double? Ram, double? Temperature, long? Uptime);

public sealed record NetworkStatus(
    bool Connected, string? Interface = null, string? Ip = null, long DownloadBps = 0, long UploadBps = 0);

/// <summary>État de la machine, lu dans /proc et /sys.</summary>
public sealed class SystemMonitor
{
    /// <summary>En dessous, plusieurs navigateurs fausseraient les moyennes.</summary>
    private static readonly TimeSpan MinSample = TimeSpan.FromMilliseconds(500);

    private readonly Lock _lock = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private (long Total, long Idle)? _cpuSample;
    private (string Name, TimeSpan At, long Received, long Sent)? _netSample;
    private TimeSpan _sampledAt;
    private (SystemStatus System, NetworkStatus Network)? _last;

    public (SystemStatus System, NetworkStatus Network) Read()
    {
        lock (_lock)
        {
            if (_last is null || _clock.Elapsed - _sampledAt >= MinSample)
            {
                _sampledAt = _clock.Elapsed;
                _last = (new(Cpu(), Ram(), Temperature(), Uptime()), Network());
            }

            return _last.Value;
        }
    }

    private double? Cpu()
    {
        if (ReadLines("/proc/stat")?.FirstOrDefault() is not { } line)
        {
            return null;
        }

        var values = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Take(8).Select(Number).ToArray();
        if (values.Length < 5)
        {
            return null;
        }

        var sample = (Total: values.Sum(), Idle: values[3] + values[4]);
        var previous = _cpuSample;
        _cpuSample = sample;
        return previous is { } p && sample.Total > p.Total
            ? Math.Round(100 * (1 - (double)(sample.Idle - p.Idle) / (sample.Total - p.Total)), 1)
            : 0;
    }

    private static double? Ram()
    {
        var lines = ReadLines("/proc/meminfo");
        long? Value(string key) =>
            lines?.FirstOrDefault(l => l.StartsWith(key, StringComparison.Ordinal)) is { } line
                ? Number(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1])
                : null;

        return Value("MemTotal:") is > 0 and var total && Value("MemAvailable:") is { } available
            ? Math.Round(100 * (1 - (double)available / total), 1)
            : null;
    }

    private static double? Temperature()
    {
        try
        {
            foreach (var zone in Directory.EnumerateDirectories("/sys/class/thermal", "thermal_zone*").Order())
            {
                if (ReadLines(Path.Combine(zone, "temp"))?.FirstOrDefault() is { } value && Number(value) > 0)
                {
                    return Math.Round(Number(value) / 1000.0, 1);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    private static long? Uptime() =>
        ReadLines("/proc/uptime")?.FirstOrDefault()?.Split(' ')[0] is { } value
            && double.TryParse(value, CultureInfo.InvariantCulture, out var seconds)
            ? (long)seconds
            : null;

    private NetworkStatus Network()
    {
        try
        {
            var candidates = NetworkInterface.GetAllNetworkInterfaces()
                .Where(i => i.OperationalStatus == OperationalStatus.Up
                    && i.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(i => (Interface: i, Properties: i.GetIPProperties()))
                // Celle qui mène à la passerelle d'abord, avant les interfaces virtuelles (Docker…).
                .OrderByDescending(c => c.Properties.GatewayAddresses.Count > 0);
            foreach (var (network, properties) in candidates)
            {
                var address = properties.UnicastAddresses
                    .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
                if (address is null)
                {
                    continue;
                }

                var statistics = network.GetIPStatistics();
                var now = _clock.Elapsed;
                var previous = _netSample;
                _netSample = (network.Name, now, statistics.BytesReceived, statistics.BytesSent);
                long download = 0, upload = 0;
                if (previous is { } p && p.Name == network.Name && now > p.At)
                {
                    var seconds = (now - p.At).TotalSeconds;
                    download = (long)(Math.Max(0, statistics.BytesReceived - p.Received) * 8 / seconds);
                    upload = (long)(Math.Max(0, statistics.BytesSent - p.Sent) * 8 / seconds);
                }

                return new(true, network.Name, address.Address.ToString(), download, upload);
            }
        }
        catch (Exception e) when (e is NetworkInformationException or PlatformNotSupportedException or IOException)
        {
        }

        return new(false);
    }

    private static string[]? ReadLines(string file)
    {
        try
        {
            return File.ReadAllLines(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static long Number(string value) =>
        long.TryParse(value.Trim(), CultureInfo.InvariantCulture, out var number) ? number : 0;
}
