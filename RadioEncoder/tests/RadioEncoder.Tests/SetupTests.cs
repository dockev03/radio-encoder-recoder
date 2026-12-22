using RadioEncoder.Setup;
using Xunit;

namespace RadioEncoder.Tests;

public sealed class SetupTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("setup-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private SetupResult Run(
        IReadOnlyDictionary<string, string> current, bool reachable, params string[] answers)
    {
        var prompt = new Prompter(new StringReader(string.Join('\n', answers) + "\n"), TextWriter.Null);
        return new Wizard(prompt, _directory, ["alsa_input.usb"], _ => reachable).Run(current);
    }

    // Station (nom, logo), source, diffusion (serveur, port, TLS, montage, identifiant, codec, débit), mot de passe.
    private static readonly string[] Common =
        ["Ma radio", "", "1", "radio.example.org", "", "", "/live", "", "", "", "secret"];

    [Fact]
    public void Primary()
    {
        var result = Run(new Dictionary<string, string>(), true, ["n", .. Common, "o", "o", "", "n"]);

        Assert.False(result.Secondary);
        Assert.Equal("alsa_input.usb", result.Values["Capture__Source"]);
        Assert.Equal("Ma radio", result.Values["Stream__StationName"]);
        Assert.Equal("true", result.Values["Stream__AutoStart"]);
        Assert.Equal("90", result.Values["LegalRecording__RetentionDays"]);
        Assert.Equal("secret", result.Secrets["stream.pass"]);
        Assert.DoesNotContain("secret", EnvFile.Format(result.Values));
    }

    [Fact]
    public void SecondaryDisablesAutoStartAndWebhooks()
    {
        var current = new Dictionary<string, string>
        {
            ["Stream__AutoStart"] = "true",
            ["Webhook__Url"] = "http://0.0.0.0:8082",
        };

        var result = Run(current, true, ["o", .. Common, "http://192.168.1.10:8081", "", "n"]);

        Assert.True(result.Secondary);
        Assert.Equal("false", result.Values["Stream__AutoStart"]);
        Assert.Equal("15", result.Values["Standby__DelaySeconds"]);
        Assert.False(result.Values.ContainsKey("Webhook__Url"));
    }

    [Fact]
    public void UnreachablePrimaryIsAskedAgain()
    {
        var result = Run(new Dictionary<string, string>(), false,
            ["o", .. Common, "http://faux:8081", "n", "http://principal:8081", "o", "", "n"]);

        Assert.Equal("http://principal:8081", result.Values["Standby__PrimaryUrl"]);
    }

    [Fact]
    public void SecondRunKeepsValuesAndPassword()
    {
        Store.Save(_directory, Run(new Dictionary<string, string>(), true, ["n", .. Common, "n", "n", "n"]));
        var current = new Dictionary<string, string>(Store.Read(_directory)) { ["Processing__Filters"] = "highpass=f=80" };

        var result = Run(current, true, "", "", "", "", "", "", "", "", "", "", "", "", "", "", "");

        Assert.Empty(result.Secrets);
        Assert.Equal("radio.example.org", result.Values["Stream__Host"]);
        Assert.Equal("highpass=f=80", result.Values["Processing__Filters"]);
    }

    [Fact]
    public void AdvancedOptionsGenerateTokenAndHideAlertUrl()
    {
        var result = Run(new Dictionary<string, string>(), true,
            ["n", .. Common, "n", "n", "o", "https://azura.example.org", "ma_station",
                "o", "https://alertes.example.org/jeton", "", "o"]);

        Assert.Equal(64, result.Secrets["webhook.token"].Length);
        Assert.Equal("https://alertes.example.org/jeton", result.Secrets["alertes.url"]);
        Assert.DoesNotContain("jeton", EnvFile.Format(result.Values).Replace(_directory, ""));
    }

    [Fact]
    public void EnvFileRoundTrip()
    {
        var values = new Dictionary<string, string> { ["Station__Name"] = "Radio \"A\" $HOME \\ `x` #1" };

        Assert.Equal(values["Station__Name"], EnvFile.Parse(EnvFile.Format(values))["Station__Name"]);
    }

    [Fact]
    public void FilesAreReadableByOwnerOnly()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Store.Save(_directory, new(new() { ["A"] = "1" }, new() { ["stream.pass"] = "secret" }));

        const UnixFileMode Owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        Assert.Equal(Owner, File.GetUnixFileMode(Path.Combine(_directory, "stream.pass")));
        Assert.Equal(Owner, File.GetUnixFileMode(Path.Combine(_directory, Store.FileName)));
    }

    [Fact]
    public void InterruptedInputThrows() =>
        Assert.Throws<EndOfStreamException>(() => Run(new Dictionary<string, string>(), true, "n"));
}
