using System.Diagnostics;
using System.Diagnostics.Metrics;
using Evidgate.BuildingBlocks.Observability;

namespace Evidgate.Modules.Identity.Login.Oidc;

/// <summary>
/// The metric names of OIDC login, in one place so the producer and a test cannot drift. A label carries a
/// closed category only: never a <c>kid</c>, key material, token, email or subject.
/// </summary>
/// <remarks>
/// <see cref="MeterName"/> is <c>EvidgateTelemetry.MeterName</c>: the module already references the
/// Observability building block, so the meter is the application's one meter and the OTel pipeline
/// picks these instruments up with it.
/// </remarks>
internal static class OidcLoginMetrics
{
    /// <summary>The application meter the OTel pipeline subscribes to.</summary>
    internal const string MeterName = EvidgateTelemetry.MeterName;

    /// <summary>Counter of JWKS document fetches, tagged by provider and outcome.</summary>
    internal const string JwksRefreshCounterName = "evidgate_oidc_jwks_refresh_total";

    /// <summary>Tag naming the login provider (closed set: <c>google</c>, <c>entra</c>).</summary>
    internal const string ProviderTag = "evidgate.oidc.provider";

    /// <summary>Tag carrying the refresh outcome (closed set: <c>succeeded</c> / <c>failed</c>).</summary>
    internal const string OutcomeTag = "evidgate.oidc.jwks.outcome";

    /// <summary>The Google provider value.</summary>
    internal const string Google = "google";

    /// <summary>The Microsoft Entra ID provider value.</summary>
    internal const string Entra = "entra";

    /// <summary>Outcome value of a completed fetch.</summary>
    internal const string Succeeded = "succeeded";

    /// <summary>Outcome value of a failed fetch.</summary>
    internal const string Failed = "failed";

    private static readonly Meter Meter = new(MeterName);

    private static readonly Counter<long> JwksRefreshes = Meter.CreateCounter<long>(
        JwksRefreshCounterName,
        unit: "{refresh}",
        description: "OIDC JWKS document fetches, by provider and outcome. Never labelled with a kid, key, token or subject.");

    /// <summary>Records one JWKS fetch attempt.</summary>
    /// <param name="provider">The closed provider value.</param>
    /// <param name="succeeded">Whether the document was fetched and parsed.</param>
    internal static void JwksRefreshed(string provider, bool succeeded)
    {
        var tags = new TagList
        {
            { ProviderTag, provider },
            { OutcomeTag, succeeded ? Succeeded : Failed },
        };

        JwksRefreshes.Add(1, tags);
    }
}
