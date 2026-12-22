namespace RadioEncoder.Core.Recording;

/// <summary>État de l'enregistrement légal, partagé avec l'API et les alertes.</summary>
public sealed class LegalStatus
{
    private volatile bool _recording;
    private volatile string? _error;

    /// <summary>Un fichier est ouvert et reçoit le son.</summary>
    public bool Recording { get => _recording; set => _recording = value; }

    /// <summary>null : pas de panne.</summary>
    public string? Error { get => _error; set => _error = value; }
}
