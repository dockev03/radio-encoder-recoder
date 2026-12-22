namespace RadioEncoder.Core.Alerts;

public enum ReturnFault
{
    None,
    Silent,
    Unreachable,
}

/// <summary>État du retour antenne ; null : pas d'écoute en cours, ou pas encore de verdict.</summary>
public sealed class ReturnStatus
{
    // Un type nullable ne peut pas être volatile : la valeur est emballée.
    private volatile object? _fault;

    public ReturnFault? Fault
    {
        get => (ReturnFault?)_fault;
        set => _fault = value;
    }
}
