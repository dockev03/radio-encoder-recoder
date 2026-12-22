using System.Text;

namespace RadioEncoder.Setup;

/// <summary>Fichier « EnvironmentFile » de systemd : une ligne CLE="valeur" par réglage.</summary>
public static class EnvFile
{
    private const string Escaped = "\\\"$`";

    public static SortedDictionary<string, string> Parse(string content)
    {
        var values = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in content.Split('\n').Select(l => l.Trim()))
        {
            var equals = line.IndexOf('=');
            if (equals <= 0 || line[0] is '#' or ';')
            {
                continue;
            }

            values[line[..equals].Trim()] = Unquote(line[(equals + 1)..].Trim());
        }

        return values;
    }

    public static string Format(IReadOnlyDictionary<string, string> values)
    {
        var content = new StringBuilder("# Écrit par radio-encoder-setup.\n");
        foreach (var (key, value) in values.OrderBy(v => v.Key, StringComparer.Ordinal))
        {
            content.Append(key).Append("=\"");
            foreach (var c in value)
            {
                if (Escaped.Contains(c))
                {
                    content.Append('\\');
                }

                content.Append(c);
            }

            content.Append("\"\n");
        }

        return content.ToString();
    }

    private static string Unquote(string value)
    {
        if (value.Length < 2 || value[0] is not ('"' or '\'') || value[^1] != value[0])
        {
            return value;
        }

        var inner = value[1..^1];
        if (value[0] == '\'')
        {
            return inner;
        }

        var result = new StringBuilder();
        for (var i = 0; i < inner.Length; i++)
        {
            if (inner[i] == '\\' && i + 1 < inner.Length && Escaped.Contains(inner[i + 1]))
            {
                i++;
            }

            result.Append(inner[i]);
        }

        return result.ToString();
    }
}
