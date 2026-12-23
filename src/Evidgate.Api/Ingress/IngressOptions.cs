using Microsoft.Extensions.Options;

namespace Evidgate.Api.Ingress;

/// <summary>
/// The server limits and request budgets of the public listener (<c>EVIDGATE__API__INGRESS__*</c>). Budgets are per
/// API instance: with N instances a caller can spend up to N times each value.
/// </summary>
public sealed class IngressOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "EVIDGATE:Api:Ingress";

    /// <summary>Largest total size of the request headers; more is 431.</summary>
    public int MaxRequestHeaderBytes { get; set; } = 32 * 1024;

    /// <summary>Largest number of request headers; more is 431.</summary>
    public int MaxRequestHeaderCount { get; set; } = 100;

    /// <summary>How long a client may take to send its headers.</summary>
    public int RequestHeadersTimeoutSeconds { get; set; } = 30;

    /// <summary>How long an idle connection is kept.</summary>
    public int KeepAliveTimeoutSeconds { get; set; } = 130;

    /// <summary>Lowest body rate, in either direction, before the connection is cut.</summary>
    public int MinDataBytesPerSecond { get; set; } = 240;

    /// <summary>How long a slow transfer is tolerated before the rate applies.</summary>
    public int MinDataGraceSeconds { get; set; } = 5;

    /// <summary>Reads one organization (or a caller that names none) may make per read window.</summary>
    public int OrgReadPermits { get; set; } = 6000;

    /// <summary>Length of the read window.</summary>
    public int OrgReadWindowSeconds { get; set; } = 60;

    /// <summary>Upload URLs one organization may be issued per presign window.</summary>
    public int OrgPresignPermits { get; set; } = 3000;

    /// <summary>Upload URLs one project token or member may be issued per presign window.</summary>
    public int CallerPresignPermits { get; set; } = 1200;

    /// <summary>Length of the presign window.</summary>
    public int PresignWindowSeconds { get; set; } = 60;

    /// <summary>Requests one address may make per window to an anonymous route that has no limiter of its own.</summary>
    public int AnonymousPermits { get; set; } = 600;

    /// <summary>Refused credentials one address may present per window before it is turned away unchecked.</summary>
    public int AuthFailurePermits { get; set; } = 600;

    /// <summary>Length of the two per-address windows.</summary>
    public int AddressWindowSeconds { get; set; } = 60;

    /// <summary>Upper bound of per-address partitions; addresses beyond it share a partition.</summary>
    public int MaxAddressPartitions { get; set; } = 16_384;
}

/// <summary>Refuses a boot whose limits the server or the limiter cannot honour.</summary>
internal sealed class IngressOptionsValidator : IValidateOptions<IngressOptions>
{
    private const int DaySeconds = 86_400;
    private const int MaxPermits = 1_000_000;

    public ValidateOptionsResult Validate(string? name, IngressOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>();
        Require(failures, nameof(options.MaxRequestHeaderBytes), options.MaxRequestHeaderBytes, 1024, 1_048_576);
        Require(failures, nameof(options.MaxRequestHeaderCount), options.MaxRequestHeaderCount, 8, 1000);
        Require(failures, nameof(options.RequestHeadersTimeoutSeconds), options.RequestHeadersTimeoutSeconds, 1, 600);
        Require(failures, nameof(options.KeepAliveTimeoutSeconds), options.KeepAliveTimeoutSeconds, 1, 3600);
        Require(failures, nameof(options.MinDataBytesPerSecond), options.MinDataBytesPerSecond, 1, 1_048_576);

        // Kestrel rejects a grace period of one second or less.
        Require(failures, nameof(options.MinDataGraceSeconds), options.MinDataGraceSeconds, 2, 600);
        Require(failures, nameof(options.OrgReadPermits), options.OrgReadPermits, 1, MaxPermits);
        Require(failures, nameof(options.OrgReadWindowSeconds), options.OrgReadWindowSeconds, 1, DaySeconds);
        Require(failures, nameof(options.OrgPresignPermits), options.OrgPresignPermits, 1, MaxPermits);
        Require(failures, nameof(options.CallerPresignPermits), options.CallerPresignPermits, 1, MaxPermits);
        Require(failures, nameof(options.PresignWindowSeconds), options.PresignWindowSeconds, 1, DaySeconds);
        Require(failures, nameof(options.AnonymousPermits), options.AnonymousPermits, 1, MaxPermits);
        Require(failures, nameof(options.AuthFailurePermits), options.AuthFailurePermits, 1, MaxPermits);
        Require(failures, nameof(options.AddressWindowSeconds), options.AddressWindowSeconds, 1, DaySeconds);
        Require(failures, nameof(options.MaxAddressPartitions), options.MaxAddressPartitions, 1, 1_048_576);

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void Require(List<string> failures, string property, int value, int min, int max)
    {
        if (value < min || value > max)
        {
            failures.Add($"EVIDGATE__API__INGRESS__{property.ToUpperInvariant()} must be between {min} and {max}.");
        }
    }
}
