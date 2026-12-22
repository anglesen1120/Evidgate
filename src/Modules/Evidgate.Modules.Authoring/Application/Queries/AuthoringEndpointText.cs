using System.Globalization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Authoring.Application.Queries;

/// <summary>
/// The two query-string readers of this surface that <c>AuthoringEndpointSupport</c> does not offer: a blank value
/// reads as absent (the catalog list routes' rule), and an optional uuid filter is a 422 rather than a silent
/// unfiltered page.
/// </summary>
internal static class AuthoringEndpointText
{
    /// <summary>An absent or empty value reads as <c>null</c>.</summary>
    /// <param name="value">The raw query value.</param>
    internal static string? Blank(string? value) => string.IsNullOrEmpty(value) ? null : value;

    /// <summary>An optional uuid filter: absent → null, unparseable → the 422 naming the member.</summary>
    /// <param name="query">The request query string.</param>
    /// <param name="name">The query key, e.g. <c>node_id</c>.</param>
    /// <param name="id">The parsed id, or null.</param>
    internal static Error? OptionalId(IQueryCollection query, string name, out Guid? id)
    {
        ArgumentNullException.ThrowIfNull(query);

        id = null;

        var raw = Blank(query[name].ToString());

        if (raw is null)
        {
            return null;
        }

        if (!Guid.TryParse(raw, out var parsed) || parsed == Guid.Empty)
        {
            return Error.Invalid(
                string.Create(CultureInfo.InvariantCulture, $"{name} must be a uuid"),
                [new ErrorDetail("/" + name, "value_invalid")]);
        }

        id = parsed;

        return null;
    }

    /// <summary>
    /// An optional boolean filter: absent → null; present but empty, or anything but <c>true</c>/<c>false</c>, is the
    /// 422 naming it — a value the caller sent is malformed, not the same request as no value.
    /// </summary>
    /// <param name="query">The request query string.</param>
    /// <param name="name">The query key, e.g. <c>covered</c>.</param>
    /// <param name="value">The parsed flag, or null.</param>
    internal static Error? OptionalBoolean(IQueryCollection query, string name, out bool? value)
    {
        ArgumentNullException.ThrowIfNull(query);

        value = null;

        if (!query.TryGetValue(name, out var rawValues))
        {
            return null;
        }

        var raw = Blank(rawValues.ToString());

        if (string.Equals(raw, "true", StringComparison.Ordinal))
        {
            value = true;

            return null;
        }

        if (string.Equals(raw, "false", StringComparison.Ordinal))
        {
            value = false;

            return null;
        }

        return Error.Invalid(
            string.Create(CultureInfo.InvariantCulture, $"{name} is true or false"),
            [new ErrorDetail("/" + name, "value_invalid")]);
    }
}
