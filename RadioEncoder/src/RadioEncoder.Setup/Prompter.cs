using System.Text;

namespace RadioEncoder.Setup;

/// <summary>Questions au terminal. Entrée seule : la valeur entre crochets est gardée.</summary>
public sealed class Prompter(TextReader input, TextWriter output, Func<string>? readSecret = null)
{
    public void Say(string message) => output.WriteLine(message);

    public string Ask(string question, string current = "", Func<string, string?>? check = null)
    {
        while (true)
        {
            output.Write(current.Length > 0 ? $"{question} [{current}] : " : $"{question} : ");
            var answer = Read().Trim();
            if (answer.Length == 0)
            {
                answer = current;
            }

            var error = answer.Any(char.IsControl) ? "Caractère interdit." : check?.Invoke(answer);
            if (error is null)
            {
                return answer;
            }

            Say(error);
        }
    }

    /// <summary>Comme <see cref="Ask"/>, mais « - » vide la valeur.</summary>
    public string AskOptional(string question, string current, Func<string, string?> check)
    {
        var answer = Ask($"{question} (« - » pour aucun)", current,
            value => value is "" or "-" ? null : check(value));
        return answer == "-" ? "" : answer;
    }

    public int AskNumber(string question, int current, int min, int max) => int.Parse(Ask(
        question, current.ToString(),
        value => int.TryParse(value, out var n) && n >= min && n <= max ? null : $"Nombre de {min} à {max} attendu."));

    public bool Confirm(string question, bool current)
    {
        var answer = Ask($"{question} ({(current ? "O/n" : "o/N")})", check:
            value => value.ToLowerInvariant() is "" or "o" or "oui" or "n" or "non" ? null : "Répondre o ou n.");
        return answer.Length == 0 ? current : answer.ToLowerInvariant()[0] == 'o';
    }

    /// <summary>Saisie masquée. Vide : garder le secret déjà enregistré.</summary>
    public string Secret(string question, bool exists)
    {
        while (true)
        {
            output.Write(exists ? $"{question} [Entrée : inchangé] : " : $"{question} : ");
            var answer = readSecret?.Invoke() ?? Read();
            if (answer.Length > 0 || exists)
            {
                return answer;
            }

            Say("Valeur obligatoire.");
        }
    }

    public static string ReadHidden()
    {
        var secret = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                return secret.ToString();
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (secret.Length > 0)
                {
                    secret.Length--;
                }
            }
            else if (!char.IsControl(key.KeyChar))
            {
                secret.Append(key.KeyChar);
            }
        }
    }

    private string Read() => input.ReadLine() ?? throw new EndOfStreamException();
}
