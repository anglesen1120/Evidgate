using System.Diagnostics.Metrics;

namespace Evidgate.BuildingBlocks.Observability;

/// <summary>The API-token authentication instrument.</summary>
public static partial class EvidgateTelemetry
{
    /// <summary>Counter of API-token authentications, tagged by outcome.</summary>
    public const string ApiTokenAuthMetricName = "api_token_auth_total";

    private static readonly Counter<long> ApiTokenAuths = EvidgateMeter.Instance.CreateCounter<long>(
        ApiTokenAuthMetricName,
        unit: "{authentication}",
        description: "API token authentications by outcome (accepted, unknown, expired, revoked, creator_inactive, denied). Never a token, a prefix or an id.");

    /// <summary>Counts one authentication of an API token.</summary>
    /// <param name="outcome">The closed outcome word.</param>
    public static void RecordApiTokenAuth(string outcome) =>
        ApiTokenAuths.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
}
