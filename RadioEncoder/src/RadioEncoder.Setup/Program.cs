using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using RadioEncoder.Setup;

if (Environment.UserName == "root")
{
    Console.Error.WriteLine("Lancer radio-encoder-setup sans sudo, avec l'utilisateur de l'encodeur.");
    return 1;
}

var directory = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "radio-encoder");
var prompt = new Prompter(Console.In, Console.Out, Console.IsInputRedirected ? null : Prompter.ReadHidden);
using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };

// Contenu de /health, ou null si aucun dashboard ne répond à cette adresse.
JsonDocument? Health(Uri address)
{
    try
    {
        using var response = http.GetAsync(address).GetAwaiter().GetResult();
        var health = JsonDocument.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
        return health.RootElement.ValueKind == JsonValueKind.Object
            && health.RootElement.TryGetProperty("status", out _) ? health : null;
    }
    catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException)
    {
        return null;
    }
}

(int Code, string Output) Run(string program, params string[] arguments)
{
    try
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true })!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }
    catch (Win32Exception)
    {
        return (127, "");
    }
}

var sources = Run("pactl", "list", "short", "sources").Output
    .Split('\n', StringSplitOptions.RemoveEmptyEntries)
    .Select(line => line.Split('\t'))
    .Where(columns => columns.Length > 1 && !columns[1].EndsWith(".monitor", StringComparison.Ordinal))
    .Select(columns => columns[1])
    .ToList();

try
{
    var wizard = new Wizard(prompt, directory, sources, address => Health(address) is not null);
    var result = wizard.Run(Store.Read(directory));
    if (!prompt.Confirm($"\nEnregistrer dans {directory} ?", true))
    {
        prompt.Say("Rien n'a été modifié.");
        return 0;
    }

    Store.Save(directory, result);

    // Un redémarrage coupe l'antenne : jamais par défaut pendant un direct.
    var live = Health(new Uri("http://127.0.0.1:8081/health")) is { } local
        && local.RootElement.TryGetProperty("requested", out var requested)
        && requested.ValueKind == JsonValueKind.True;
    if (live)
    {
        prompt.Say("ATTENTION : la diffusion est demandée, un redémarrage la coupe.");
    }

    string[] units = ["radio-encoder.service", "radio-encoder-web.service"];
    if (prompt.Confirm("Activer et (re)démarrer les services ?", !live))
    {
        string[][] commands = [["daemon-reload"], ["enable", .. units], ["restart", .. units]];
        foreach (var command in commands)
        {
            if (Run("systemctl", ["--user", .. command]).Code != 0)
            {
                prompt.Say($"Échec : systemctl --user {string.Join(' ', command)}");
                return 1;
            }
        }
    }

    prompt.Say("\nÀ lancer toi-même :");
    prompt.Say($"  sudo loginctl enable-linger {Environment.UserName}");
    prompt.Say("  sudo ufw allow from <sous-réseau de la régie> to any port 8081 proto tcp");
    if (result.Values.ContainsKey("Webhook__Url"))
    {
        prompt.Say("  sudo ufw allow from <IP du poste AntennaLive> to any port 8082 proto tcp");
    }

    prompt.Say("Code d'installation du premier compte : journalctl --user -u radio-encoder-web");
    return 0;
}
catch (EndOfStreamException)
{
    Console.Error.WriteLine("\nSaisie interrompue : rien n'a été modifié.");
    return 1;
}
