namespace Isolation.Tests.RedTeam;

/// <summary>The kinds of cross-tenant attack the red-team suite runs.</summary>
public enum AttackClass
{
    /// <summary>Lists, searches and cursor routes answer own rows only and refuse a foreign cursor.</summary>
    ListsAndCursors,

    /// <summary>Every definer function and view the application role may use, with another org's ids and with no tenant.</summary>
    DefinerFunctions,

    /// <summary>Downloads of foreign or deleted files, upload keys of another org, signed URLs with a changed key.</summary>
    Files,

    /// <summary>Report and trace viewer hosts: another file's token, the other host, after expiry.</summary>
    ViewerHosts,

    /// <summary>Share links with swapped ids.</summary>
    ShareLinks,

    /// <summary>Agent, hosted-worker and job tokens on another org's pool, job, run, slot or script.</summary>
    MachineTokens,

    /// <summary>CI and API tokens on another project of the same org.</summary>
    SiblingProjectTokens,

    /// <summary>An operator without a grant, or with a grant for one org reading another.</summary>
    Operator,

    /// <summary>A queued task or outbox row naming another org's ids touches nothing there.</summary>
    BackgroundWork,

    /// <summary>Foreign and nonexistent answer alike, and no id, name or count of the other org appears.</summary>
    ErrorAnswers,

    /// <summary>A membership or grant removed between two requests of one session.</summary>
    RevokedAccess,
}

/// <summary>The attack class one red-team test proves a defence against.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class AttackAttribute(AttackClass attackClass) : Attribute
{
    /// <summary>The class.</summary>
    public AttackClass Class { get; } = attackClass;
}
