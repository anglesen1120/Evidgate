using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Catalog.Domain;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Catalog.Application;

/// <summary>Errors of the fixture routes.</summary>
internal static class FixtureErrors
{
    internal static Error NotFound => Error.NotFound("no fixture with that id is visible to this tenant");

    internal static Error KeyTaken => Error.Conflict(ApiErrorCode.FixtureKeyTaken, "that fixture key is already used by a fixture of this project");

    /// <summary>
    /// The per-fixture lock is held by another request. Nothing was changed, and the same request succeeds once the
    /// holder finishes, so the envelope says the call may be retried unchanged.
    /// </summary>
    internal static Error Contended => new(
        ApiErrorCode.Unavailable,
        "the fixture is being changed by another request; retry shortly",
        StatusCodes.Status503ServiceUnavailable,
        Retryable: true);

    internal static Error Invalid(string message, params ErrorDetail[] details) => Error.Invalid(message, details);

    /// <summary>
    /// A suite revision names a fixture this project does not hold at that revision: one code for an unknown fixture, an
    /// unknown revision and another project's fixture, so a caller cannot probe which of the three it hit.
    /// </summary>
    internal static Error CrossProject(IReadOnlyList<ErrorDetail> details) => new(
        ApiErrorCode.CrossProjectMember,
        "a fixture requirement names a fixture or a revision that does not exist in this project",
        StatusCodes.Status422UnprocessableEntity,
        Retryable: false,
        Details: details);

    /// <summary>A fixture field carries a secret-shaped value: 422 with the field pointer, the value never echoed.</summary>
    /// <param name="details">One <c>secret_value</c> detail per refused field.</param>
    internal static Error SecretValueRejected(IReadOnlyList<ErrorDetail> details) => CatalogErrors.SecretValueRejected(details);
}

/// <summary>Collects the secret-shaped fixture fields so create and revision refuse the same way, after scope checks.</summary>
internal static class FixtureSecretFields
{
    /// <summary>The <c>secret_value</c> details of the supplied fields; empty when every field is accepted.</summary>
    /// <param name="fixtureKey">The fixture key when creating, or null when appending to an existing fixture.</param>
    /// <param name="bodyRef">The body pointer.</param>
    /// <param name="seedVersion">The seed version as sent.</param>
    public static List<ErrorDetail> SecretDetails(string? fixtureKey, string? bodyRef, string? seedVersion)
    {
        var details = new List<ErrorDetail>();
        if (fixtureKey is not null && CatalogSecretRule.NameCarriesSecret(fixtureKey))
        {
            details.Add(new ErrorDetail("/fixture_key", "secret_value"));
        }

        if (CatalogSecretRule.NameCarriesSecret(bodyRef))
        {
            details.Add(new ErrorDetail("/body_ref", "secret_value"));
        }

        if (CatalogSecretRule.NameCarriesSecret(seedVersion?.Trim()))
        {
            details.Add(new ErrorDetail("/seed_version", "secret_value"));
        }

        return details;
    }
}
