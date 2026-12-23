namespace Evidgate.Modules.Healing.Application;

/// <summary>How a generation call's answer ended, as far as who pays for it is concerned.</summary>
internal enum AuthoringOutcome
{
    /// <summary>The answer was usable and its drafts were written.</summary>
    Written,

    /// <summary>The answer broke the schema, the caller's structure check, or carried text the store cannot hold.</summary>
    Unusable,

    /// <summary>The healing switch (or the provider) went off while the provider was answering.</summary>
    SwitchedOff,

    /// <summary>The tenant withdrew its opt-in during the call.</summary>
    ConsentRevoked,

    /// <summary>The targets were accepted, edited or deleted during the call.</summary>
    TargetsChanged,

    /// <summary>The write refused: a parent was deleted, or the writer rejected the drafts.</summary>
    WriteRefused,

    /// <summary>The caller canceled the run.</summary>
    Canceled,
}

/// <summary>Who bears the provider's cost of one call.</summary>
internal enum AuthoringPayer
{
    Tenant,
    Platform,
}

/// <summary>
/// The one table of who pays for an authoring-generation answer: the tenant pays when the answer was usable or the
/// tenant's own action wasted it, the platform when the fault is ours or the answer cannot be used. The gateway
/// decides <c>Unusable</c>, <c>SwitchedOff</c> and <c>Written</c> before it settles. The other outcomes happen after
/// that, when the call is already consumed: their rows record that the tenant keeps paying, and no code reads them.
/// </summary>
internal static class AuthoringChargeRule
{
    private static readonly Dictionary<AuthoringOutcome, AuthoringPayer> Table =
        new Dictionary<AuthoringOutcome, AuthoringPayer>
        {
            [AuthoringOutcome.Written] = AuthoringPayer.Tenant,
            [AuthoringOutcome.Unusable] = AuthoringPayer.Platform,
            [AuthoringOutcome.SwitchedOff] = AuthoringPayer.Platform,
            [AuthoringOutcome.ConsentRevoked] = AuthoringPayer.Tenant,
            [AuthoringOutcome.TargetsChanged] = AuthoringPayer.Tenant,
            [AuthoringOutcome.WriteRefused] = AuthoringPayer.Tenant,
            [AuthoringOutcome.Canceled] = AuthoringPayer.Tenant,
        };

    /// <summary>Every outcome with its payer, in declaration order.</summary>
    internal static IEnumerable<KeyValuePair<AuthoringOutcome, AuthoringPayer>> Rows => Table;

    /// <summary>Who bears the cost of an answer that ended as <paramref name="outcome"/>.</summary>
    internal static AuthoringPayer PayerFor(AuthoringOutcome outcome) => Table[outcome];
}
