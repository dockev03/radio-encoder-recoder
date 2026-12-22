namespace RadioEncoder.Core.Backup;

/// <summary>État du fichier de secours, partagé avec l'API et les alertes.</summary>
public sealed class BackupFileStatus
{
    private volatile bool _active;
    private volatile string? _error;

    /// <summary>Le fichier remplace le son d'entrée.</summary>
    public bool Active { get => _active; set => _active = value; }

    /// <summary>null : fichier lisible, ou pas encore vérifié.</summary>
    public string? Error { get => _error; set => _error = value; }
}
