using RadioEncoder.Core.Metering;

namespace RadioEncoder.Core.Alerts;

public readonly record struct AlertChange(string Code, string Label, bool Active);

/// <summary>Débuts et fins des alertes à envoyer.</summary>
public sealed class AlertTracker(TimeSpan streamDelay)
{
    private readonly HashSet<string> _active = [];
    private TimeSpan? _downSince;

    /// <param name="audio">null : pas de son reçu, les alertes audio en cours sont conservées.</param>
    /// <param name="returned">null : retour non écouté ; ses alertes durent tant que la diffusion est demandée.</param>
    public IReadOnlyList<AlertChange> Update(
        AudioAlerts? audio, bool requested, bool live, TimeSpan now, ReturnFault? returned = null,
        bool legalFailed = false, bool backupActive = false, bool backupFailed = false,
        bool standbyActive = false)
    {
        List<AlertChange> changes = [];
        if (audio is { } alerts)
        {
            Set(changes, "silence", "blanc", alerts.HasFlag(AudioAlerts.Silence));
            Set(changes, "left_lost", "canal gauche perdu", alerts.HasFlag(AudioAlerts.LeftLost));
            Set(changes, "right_lost", "canal droit perdu", alerts.HasFlag(AudioAlerts.RightLost));
        }

        _downSince = requested && !live ? _downSince ?? now : null;
        Set(changes, "stream_down", "diffusion coupée", now - _downSince >= streamDelay);
        if ((requested ? returned : ReturnFault.None) is { } fault)
        {
            Set(changes, "return_silent", "retour antenne muet", fault == ReturnFault.Silent);
            Set(changes, "return_unreachable", "retour antenne injoignable", fault == ReturnFault.Unreachable);
        }

        Set(changes, "legal_failed", "enregistrement légal en panne", legalFailed);
        Set(changes, "backup_active", "fichier de secours à l'antenne", backupActive);
        Set(changes, "backup_failed", "fichier de secours inutilisable", backupFailed);
        Set(changes, "standby_active", "PC de secours à l'antenne", standbyActive);
        return changes;
    }

    private void Set(List<AlertChange> changes, string code, string label, bool active)
    {
        if (active ? _active.Add(code) : _active.Remove(code))
        {
            changes.Add(new(code, label, active));
        }
    }
}
