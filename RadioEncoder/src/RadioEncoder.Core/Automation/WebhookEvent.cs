using System.Globalization;
using System.Text.Json;

namespace RadioEncoder.Core.Automation;

/// <summary>Corps envoyé par AntennaLive : {"event":…,"title":…,"artist":…,"live":…,"time":…}.</summary>
public sealed record WebhookEvent(string Event, DateTimeOffset Time, string Title = "", string Artist = "", bool? Live = null)
{
    public const string LiveChanged = "live.changed";
    public const string TrackStarted = "track.started";

    private const int MaxText = 300;

    /// <returns>null si le corps est inexploitable.</returns>
    public static WebhookEvent? Parse(ReadOnlyMemory<byte> body, DateTimeOffset now)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "event") is not { Length: > 0 } name)
            {
                return null;
            }

            var time = DateTimeOffset.TryParse(
                Text(root, "time"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var sent)
                ? sent
                : now;

            // Le modèle d'AntennaLive remplace {{live}} par du texte : accepter les deux formes.
            bool? live = root.TryGetProperty("live", out var value) ? value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String when bool.TryParse(value.GetString(), out var parsed) => parsed,
                _ => null,
            } : null;

            var result = new WebhookEvent(name, time, Text(root, "title") ?? "", Text(root, "artist") ?? "", live);
            return name switch
            {
                LiveChanged when live is null => null,
                TrackStarted when result.Title.Length == 0 && result.Artist.Length == 0 => null,
                _ => result,
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = new string([.. value.GetString()!.Select(c => char.IsControl(c) ? ' ' : c)]).Trim();
        return text.Length > MaxText ? text[..MaxText] : text;
    }
}
