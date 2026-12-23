namespace RadioEncoder.Setup;

/// <summary>Dossier de configuration, lisible par son seul propriétaire.</summary>
public static class Store
{
    public const string FileName = "encoder.env";

    public static IReadOnlyDictionary<string, string> Read(string directory)
    {
        var path = Path.Combine(directory, FileName);
        return EnvFile.Parse(File.Exists(path) ? File.ReadAllText(path) : "");
    }

    public static void Save(string directory, SetupResult result)
    {
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(directory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        foreach (var (name, secret) in result.Secrets)
        {
            Write(Path.Combine(directory, name), secret + "\n");
        }

        // En dernier : les services ne démarrent que si ce fichier existe.
        Write(Path.Combine(directory, FileName), EnvFile.Format(result.Values));
    }

    private static void Write(string path, string content)
    {
        var temporary = path + ".tmp";
        File.Delete(temporary);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var writer = new StreamWriter(temporary, options))
        {
            writer.Write(content);
        }

        File.Move(temporary, path, overwrite: true);
    }
}
