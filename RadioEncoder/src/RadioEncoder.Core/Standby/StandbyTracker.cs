using RadioEncoder.Core.Streaming;

namespace RadioEncoder.Core.Standby;

/// <summary>État annoncé par le PC principal.</summary>
public sealed record PrimaryReport(bool Requested, bool Live);

public enum StandbyAction
{
    None,
    TakeOver,

    /// <summary>Le principal est revenu avant que le secours ait pu passer en direct.</summary>
    Release,
}

/// <summary>
/// Décide quand prendre l'antenne. Le secours n'est armé que si la diffusion du principal est voulue ; un arrêt
/// local le désarme, pour laisser le principal revenir.
/// </summary>
public sealed class StandbyTracker(TimeSpan delay, bool armed)
{
    private bool? _requested;
    private bool _wasLocal;
    private TimeSpan? _failingSince;
    private TimeSpan? _liveSince;

    public bool Armed { get; private set; } = armed;

    /// <param name="primary">null : principal injoignable.</param>
    /// <param name="local">Origine de la diffusion de ce PC ; null : aucune.</param>
    public StandbyAction Update(PrimaryReport? primary, StartOrigin? local, bool localLive, TimeSpan now)
    {
        if (_wasLocal && local is null)
        {
            Armed = false;
        }

        _wasLocal = local is not null;
        if (primary is not null)
        {
            if (!primary.Requested)
            {
                Armed = false;
            }
            else if (primary.Live || _requested == false)
            {
                Armed = true;
            }

            _requested = primary.Requested;
        }

        _failingSince = primary is null or { Requested: true, Live: false } ? _failingSince ?? now : null;
        _liveSince = primary is { Live: true } ? _liveSince ?? now : null;
        if (local is null)
        {
            return Armed && now - _failingSince >= delay ? StandbyAction.TakeOver : StandbyAction.None;
        }

        if (local != StartOrigin.Standby || localLive || !(now - _liveSince >= delay))
        {
            return StandbyAction.None;
        }

        // Cet arrêt-là ne vient pas de l'opérateur : le secours reste armé.
        _wasLocal = false;
        return StandbyAction.Release;
    }
}
