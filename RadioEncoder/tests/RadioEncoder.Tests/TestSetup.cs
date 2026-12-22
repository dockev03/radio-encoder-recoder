using System.Runtime.CompilerServices;

namespace RadioEncoder.Tests;

internal static class TestSetup
{
    /// <summary>Les hôtes de test ne doivent pas se disputer le socket par défaut : l'API est activée à la demande.</summary>
    [ModuleInitializer]
    internal static void DisableApi() => Environment.SetEnvironmentVariable("Api__Enabled", "false");
}
