namespace Isolation.Tests;

/// <summary>The identity tables no runtime role may read directly.</summary>
public sealed partial class ResolverTests
{
    /// <summary>
    /// The platform identity tables of AC5 (D12): they hold no customer business data and are
    /// reached only through a membership, never by a direct tenant read. The contract is
    /// therefore stronger than the resolved tables' — the app role must hold no direct SELECT
    /// on them at all, FORCE row level security or not (02.9.1 §8 T1). The exception list
    /// allows the entry before the migration that creates the table, so an absent one is reported
    /// as inert rather than skipped.
    /// </summary>
    private static readonly string[] PlatformIdentityTables = ["public.user", "public.user_identity", "public.session"];

    /// <summary>
    /// The table-level privileges a platform identity table must never grant the app role. A
    /// direct SELECT is the read hole of AC5; a write privilege is a hole too — it lets the app
    /// role mutate an identity row outside the resolver and the membership path (SEC5).
    /// </summary>
    private static readonly string[] PlatformIdentityWritePrivileges =
        ["INSERT", "UPDATE", "DELETE", "TRUNCATE", "REFERENCES"];
}
