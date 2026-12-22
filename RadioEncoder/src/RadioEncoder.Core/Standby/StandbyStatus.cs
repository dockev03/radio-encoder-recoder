namespace RadioEncoder.Core.Standby;

/// <summary>Ce que le PC de secours voit du principal ; null : pas encore interrogé.</summary>
public sealed class StandbyStatus
{
    private volatile StandbyView? _view;

    public StandbyView? View { get => _view; set => _view = value; }
}

/// <param name="Primary">null : principal injoignable.</param>
/// <param name="Armed">Prêt à prendre l'antenne si le principal tombe.</param>
public sealed record StandbyView(PrimaryReport? Primary, bool Armed);
