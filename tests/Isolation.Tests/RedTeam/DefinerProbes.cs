using System.Security.Cryptography;

namespace Isolation.Tests.RedTeam;

/// <summary>
/// One function that answers without a tenant: the reason it may, what a caller who holds no key gets
/// (<paramref name="Nothing"/>), and the same function with a real key, which must answer differently.
/// </summary>
internal sealed record DefinerProbe(
    string Signature,
    string Why,
    Func<RedTeamFixture, DefinerCall> Blind,
    string[] Nothing,
    Func<RedTeamFixture, DefinerCall> Held);

/// <summary>The closed exemption list: keyed lookups that run before a tenant exists, and platform rows.</summary>
internal static partial class DefinerProbes
{
    private const string BySecret = "keyed by a secret or its hash";
    private const string ById = "keyed by an id the caller must already hold";
    private const string ByUser = "user-wide by design: the application authenticates the user before it names one";
    private const string Platform = "platform rows, no organization column";

    private const string Now = "now()";
    private const string Lifetimes = "now() + interval '1 hour', now() + interval '1 day'";

    private static readonly Guid Unknown = Guid.Empty;

    public static IReadOnlyList<DefinerProbe> All => [.. PlatformProbes, .. LookupProbes, .. IdentityProbes, .. SessionProbes];

    private static byte[] Guess() => RandomNumberGenerator.GetBytes(32);

    private static Guid NewId() => Guid.CreateVersion7();

    private static string Prefix() => Guid.NewGuid().ToString("N")[..12];

    private static string[] Rows(params string[] rows) => rows;

    private static DefinerCall Sql(string from, params (string Name, object Value)[] parameters) => new(from, parameters);
}
