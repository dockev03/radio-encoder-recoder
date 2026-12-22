namespace RadioEncoder.Core.Streaming;

public static class RetryPolicy
{
    private static readonly int[] StreamSeconds = [1, 2, 5, 10, 30];
    private static readonly int[] CaptureSeconds = [1, 2, 5];

    /// <param name="error">Cause de l'échec.</param>
    /// <param name="failures">Nombre d'échecs consécutifs, à partir de 1.</param>
    public static TimeSpan ForStream(Exception error, int failures) => error switch
    {
        // Identifiants refusés : inutile d'insister, au risque d'être banni.
        IcecastRejectedException { StatusCode: 401 } => TimeSpan.FromMinutes(1),
        // Point de montage occupé, souvent par notre ancienne connexion.
        IcecastRejectedException { StatusCode: 403 } => TimeSpan.FromSeconds(10),
        _ => Step(StreamSeconds, failures),
    };

    public static TimeSpan ForCapture(int failures) => Step(CaptureSeconds, failures);

    private static TimeSpan Step(int[] seconds, int failures) =>
        TimeSpan.FromSeconds(seconds[Math.Clamp(failures - 1, 0, seconds.Length - 1)]);
}
