using System.Buffers;
using System.Globalization;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Identity.Login;
using Evidgate.Modules.Identity.Login.Google;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Evidgate.Modules.Identity.Operators;

/// <summary>
/// Platform staff sign-in (<c>EVIDGATE:Operator</c>): the operator origin, the dedicated Google Workspace
/// client of the platform owner's tenant, the two-step verification attestation and the database credential
/// that reaches the staff rows. Every part is optional at boot and nothing signs in until all are present.
/// </summary>
internal sealed class OperatorAuthOptions
{
    /// <summary>Configuration section.</summary>
    public const string SectionName = "EVIDGATE:Operator";

    /// <summary>https origin of the operator ingress; every operator route answers 404 on any other host.</summary>
    public string? Origin { get; init; }

    /// <summary>OAuth client id of the workforce client. Never the customer login client.</summary>
    public string? ClientId { get; init; }

    /// <summary>Secret of the workforce client, resolved through <see cref="ISecretProvider"/>.</summary>
    public string? ClientSecret { get; internal set; }

    /// <summary>The Workspace domain the validated ID token's <c>hd</c> claim must equal.</summary>
    public string? HostedDomain { get; init; }

    /// <summary>Who confirmed that the Workspace enforces two-step verification, when, and where the proof is.</summary>
    public OperatorAssuranceOptions Assurance { get; init; } = new();

    /// <summary>Connection string of the <c>evidgate_operator_auth</c> role, resolved through <see cref="ISecretProvider"/>.</summary>
    public string? ConnectionString { get; internal set; }

    /// <summary>
    /// Connection string of the <c>evidgate_operator</c> role, resolved through <see cref="ISecretProvider"/>. Absent,
    /// staff sign-in still works and every tenant-scoped operator route stays refused.
    /// </summary>
    public string? DataConnectionString { get; internal set; }

    /// <summary>
    /// Where the built operator console is served from: a directory with one folder per locale and the CSP template
    /// the web build wrote. A relative path is resolved against the content root. Absent files leave every console
    /// path answering 404.
    /// </summary>
    public string? ConsoleDirectory { get; init; } = OperatorConsole.DefaultDirectory;

    /// <summary><see cref="Origin"/> as a URI, or null when it is absent.</summary>
    public Uri? OriginUri =>
        !string.IsNullOrWhiteSpace(Origin) && Uri.TryCreate(Origin, UriKind.Absolute, out var origin) ? origin : null;

    /// <summary>The redirect URI registered at the workforce client, fixed by <see cref="Origin"/>.</summary>
    public Uri? CallbackUri => OriginUri is { } origin ? new Uri(origin, OperatorPaths.Callback) : null;

    /// <summary>Whether the client, the tenant and the database credential are all present.</summary>
    public bool IsConfigured =>
        CallbackUri is not null
        && !string.IsNullOrWhiteSpace(ClientId)
        && !string.IsNullOrWhiteSpace(ClientSecret)
        && !string.IsNullOrWhiteSpace(HostedDomain)
        && !string.IsNullOrWhiteSpace(ConnectionString);
}

/// <summary>
/// The deployment attestation that stands in for a multi-factor claim, which Google's ID token does not carry.
/// </summary>
internal sealed class OperatorAssuranceOptions
{
    /// <summary>Format of <see cref="CheckedOn"/>.</summary>
    internal const string DateFormat = "yyyy-MM-dd";

    /// <summary>Who read the Workspace admin console.</summary>
    public string? CheckedBy { get; init; }

    /// <summary>The day it was read, as <c>yyyy-MM-dd</c>.</summary>
    public string? CheckedOn { get; init; }

    /// <summary>Where the evidence is kept (a ticket or document reference).</summary>
    public string? Evidence { get; init; }
}

/// <summary>Whether the attestation still allows a sign-in.</summary>
internal enum OperatorAssurance
{
    Current,
    Missing,
    Expired,
    Future,
}

internal static class OperatorAssuranceRule
{
    /// <summary>How long one check of the Workspace setting is trusted.</summary>
    internal const int MaxAgeDays = 90;

    internal static OperatorAssurance Evaluate(OperatorAssuranceOptions assurance, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(assurance);

        if (string.IsNullOrWhiteSpace(assurance.CheckedBy)
            || string.IsNullOrWhiteSpace(assurance.Evidence)
            || !TryParseDate(assurance.CheckedOn, out var checkedOn))
        {
            return OperatorAssurance.Missing;
        }

        if (checkedOn > today)
        {
            return OperatorAssurance.Future;
        }

        return today.DayNumber - checkedOn.DayNumber > MaxAgeDays ? OperatorAssurance.Expired : OperatorAssurance.Current;
    }

    internal static bool TryParseDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value, OperatorAssuranceOptions.DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}

/// <summary>Resolves the two operator secrets after the binder, which skips the internal setters.</summary>
internal sealed class OperatorAuthOptionsSecretPostConfigure(ISecretProvider secrets) : IPostConfigureOptions<OperatorAuthOptions>
{
    public void PostConfigure(string? name, OperatorAuthOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.ClientSecret = secrets.GetSecret(SecretNames.OperatorClientSecret);
        options.ConnectionString = secrets.GetSecret(SecretNames.OperatorConnectionString);
        options.DataConnectionString = secrets.GetSecret(SecretNames.OperatorDataConnectionString);
    }
}

/// <summary>
/// Refuses a present value that would weaken the boundary; absent values leave sign-in off. Messages name the
/// key and never a value.
/// </summary>
internal sealed class OperatorAuthOptionsValidator(IOptions<LoginOptions> login, IOptions<GoogleLoginOptions> customer)
    : IValidateOptions<OperatorAuthOptions>
{
    private const int MaxValueLength = 1024;

    private static readonly SearchValues<char> Whitespace = SearchValues.Create(" \t\r\n");

    /// <summary>Characters that turn a domain name into an address, a URL or a wildcard.</summary>
    private static readonly SearchValues<char> NotInDomain = SearchValues.Create(" \t\r\n@/:*");

    public ValidateOptionsResult Validate(string? name, OperatorAuthOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>();
        CheckOrigin(failures, options, login.Value.PublicBaseUrl);
        CheckClient(failures, options, customer.Value);
        CheckHostedDomain(failures, options.HostedDomain);

        if (!string.IsNullOrWhiteSpace(options.Assurance.CheckedOn) && !OperatorAssuranceRule.TryParseDate(options.Assurance.CheckedOn, out _))
        {
            failures.Add($"{OperatorAuthOptions.SectionName}:Assurance:CheckedOn must be a date written {OperatorAssuranceOptions.DateFormat}");
        }

        CheckConnectionString(failures, options.ConnectionString);
        CheckDataConnectionString(failures, options.DataConnectionString);

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void CheckOrigin(List<string> failures, OperatorAuthOptions options, string? publicBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(options.Origin))
        {
            return;
        }

        if (options.OriginUri is not { } origin
            || origin.Scheme != Uri.UriSchemeHttps
            || string.IsNullOrEmpty(origin.Host)
            || origin.UserInfo.Length != 0
            || origin.AbsolutePath != "/"
            || origin.Query.Length != 0
            || origin.Fragment.Length != 0)
        {
            failures.Add($"{OperatorAuthOptions.SectionName}:Origin must be an https origin with no path, query or fragment");
            return;
        }

        // Cookies ignore the port, so the host name alone separates the two cookie jars.
        if (Uri.TryCreate(publicBaseUrl, UriKind.Absolute, out var customerOrigin)
            && string.Equals(customerOrigin.IdnHost, origin.IdnHost, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add($"{OperatorAuthOptions.SectionName}:Origin must not share a host name with {LoginOptions.SectionName}:PublicBaseUrl");
        }
    }

    private static void CheckClient(List<string> failures, OperatorAuthOptions options, GoogleLoginOptions customer)
    {
        CheckSingleValue(failures, nameof(OperatorAuthOptions.ClientId), options.ClientId);
        CheckSingleValue(failures, nameof(OperatorAuthOptions.ClientSecret), options.ClientSecret);

        if (!string.IsNullOrWhiteSpace(options.ClientId)
            && string.Equals(options.ClientId, customer.ClientId, StringComparison.Ordinal))
        {
            failures.Add($"{OperatorAuthOptions.SectionName}:ClientId must be a dedicated client, not the customer login client");
        }

        if (!string.IsNullOrWhiteSpace(options.ClientSecret)
            && string.Equals(options.ClientSecret, customer.ClientSecret, StringComparison.Ordinal))
        {
            failures.Add($"{OperatorAuthOptions.SectionName}:ClientSecret must be the dedicated client's own secret");
        }
    }

    private static void CheckSingleValue(List<string> failures, string property, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value) && (value.Length > MaxValueLength || value.AsSpan().ContainsAny(Whitespace)))
        {
            failures.Add($"{OperatorAuthOptions.SectionName}:{property} must be a single value of at most {MaxValueLength} characters");
        }
    }

    private static void CheckHostedDomain(List<string> failures, string? domain)
    {
        if (!string.IsNullOrWhiteSpace(domain)
            && (domain.Length > 253
                || domain.AsSpan().ContainsAny(NotInDomain)
                || !domain.Contains('.', StringComparison.Ordinal)
                || Uri.CheckHostName(domain) != UriHostNameType.Dns))
        {
            failures.Add($"{OperatorAuthOptions.SectionName}:HostedDomain must be one domain name, such as example.com");
        }
    }

    /// <summary>The login that may read under a grant; any other would bypass the grant policies.</summary>
    private const string DataRole = "evidgate_operator";

    private static void CheckDataConnectionString(List<string> failures, string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        const string key = $"{OperatorAuthOptions.SectionName}:{nameof(OperatorAuthOptions.DataConnectionString)}";
        try
        {
            if (!string.Equals(new NpgsqlConnectionStringBuilder(connectionString).Username, DataRole, StringComparison.Ordinal))
            {
                failures.Add($"{key} must sign in as {DataRole}");
            }
        }
        catch (ArgumentException)
        {
            failures.Add($"{key} is not a PostgreSQL connection string");
        }
    }

    private static void CheckConnectionString(List<string> failures, string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        try
        {
            _ = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            failures.Add($"{OperatorAuthOptions.SectionName}:ConnectionString is not a PostgreSQL connection string");
        }
    }
}
