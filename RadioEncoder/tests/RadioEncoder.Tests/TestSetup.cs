using System.Runtime.CompilerServices;

namespace RadioEncoder.Tests;

internal static class TestSetup
{
    /// <summary>Les hôtes de test ne doivent pas se disputer le socket par défaut : l'API est activée à la demande.
    /// Leur journal ne va pas dans celui de la machine.</summary>
    [ModuleInitializer]
    internal static void DisableApi()
    {
        Environment.SetEnvironmentVariable("Api__Enabled", "false");
        Environment.SetEnvironmentVariable(
            "Journal__Directory", Path.Combine(Path.GetTempPath(), "radio-encoder-tests-journal"));
    }
}
