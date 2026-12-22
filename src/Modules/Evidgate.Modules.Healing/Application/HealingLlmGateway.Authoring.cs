namespace Evidgate.Modules.Healing.Application;

internal sealed partial class HealingLlmGateway
{
    /// <summary>
    /// The credit one call holds before the provider is reached, computed from the same estimate and attempt
    /// allowance the gateway reserves, so a preflight answer cannot disagree with what the invoke path will demand.
    /// </summary>
    internal long AuthoringReserveMicro() => ReserveMicro();
}
