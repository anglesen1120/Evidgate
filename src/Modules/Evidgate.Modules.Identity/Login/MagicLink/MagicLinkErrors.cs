using System.Globalization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Identity.Login.MagicLink;

/// <summary>The fixed answers of the e-mail sign-in link routes: every message is written here and none comes from the request or the database.</summary>
internal static class MagicLinkErrors
{
    /// <summary>422 <c>request_invalid</c>: the body was not a JSON object of the contract's shape.</summary>
    public static Error InvalidBody(string message) => Error.Invalid(message, [new ErrorDetail("body", "invalid")]);

    /// <summary>422 <c>request_invalid</c> naming the one field that was unusable.</summary>
    /// <param name="field">The wire member name (<c>email</c> or <c>token</c>).</param>
    /// <param name="message">The contract's own description of the refusal.</param>
    public static Error InvalidField(string field, string message) => Error.Invalid(message, [new ErrorDetail(field, "invalid")]);

    /// <summary>503 <c>unavailable</c>, retryable: an absent pepper, seam or base URL, or a store fault.</summary>
    public static Error ServiceUnavailable { get; } = new(
        ApiErrorCode.Unavailable,
        "the sign-in service is not available; retry shortly",
        StatusCodes.Status503ServiceUnavailable,
        Retryable: true);

    /// <summary>
    /// The 503 every missing-configuration and store-fault answer uses, with <c>Retry-After</c> set from the
    /// login options. One value for every cause, so the route is no oracle for what is provisioned.
    /// </summary>
    /// <param name="context">The response that carries the header.</param>
    /// <param name="login">The bound login options.</param>
    public static Error Unavailable(HttpContext context, LoginOptions login)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(login);

        context.Response.Headers.RetryAfter = login.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);

        return ServiceUnavailable;
    }

    /// <summary>401 <c>token_invalid</c>: unknown, expired, replayed, killed or another browser's challenge.</summary>
    public static Error TokenInvalid => LoginErrors.TokenInvalid;
}
