using System.Globalization;
using System.Text;

namespace Evidgate.Modules.Identity.Contracts;

/// <summary>Body of <c>POST /v1/hosted-workers/token</c>.</summary>
/// <param name="Assertion">An ES256 JWT signed with the worker's private key.</param>
public sealed record HostedWorkerTokenRequest(string? Assertion)
{
    /// <summary>The record's textual form without the assertion, which authenticates until it expires.</summary>
    /// <param name="builder">The builder the record's text is written into.</param>
    /// <returns><see langword="true"/>, because this method always writes members.</returns>
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Assertion = ")
            .Append(Assertion is null ? "none" : Assertion.Length.ToString(CultureInfo.InvariantCulture) + " chars");
        return true;
    }
}

/// <summary>A short hosted worker token; its only right is <c>job:claim</c>.</summary>
/// <param name="Token">The bearer token.</param>
/// <param name="ExpiresAt">When the token stops authenticating.</param>
public sealed record HostedWorkerTokenResponse(string Token, DateTimeOffset ExpiresAt)
{
    /// <summary>The record's textual form without the token.</summary>
    /// <param name="builder">The builder the record's text is written into.</param>
    /// <returns><see langword="true"/>, because this method always writes members.</returns>
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Token = ").Append(Token.Length.ToString(CultureInfo.InvariantCulture)).Append(" chars");
        builder.Append(", ExpiresAt = ").Append(ExpiresAt);
        return true;
    }
}
