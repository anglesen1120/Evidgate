using System.Globalization;
using Evidgate.BuildingBlocks.SharedKernel.Results;

namespace Evidgate.BuildingBlocks.SharedKernel.Api;

/// <summary>The <c>ETag</c> of a versioned row and the <c>If-Match</c> that answers it.</summary>
public static class EntityTag
{
    /// <summary>The tag of <paramref name="version"/>: the number, quoted.</summary>
    public static string ForVersion(int version) => string.Create(CultureInfo.InvariantCulture, $"\"{version}\"");

    /// <summary>
    /// Reads the version an <c>If-Match</c> value names, weak or quoted or bare: absent is 422 <c>/If-Match</c>
    /// <c>required</c>, anything but a positive integer is 422 <c>invalid</c>.
    /// </summary>
    /// <param name="ifMatch">The raw header value.</param>
    /// <param name="version">The version the caller read, on success.</param>
    public static Error? ReadIfMatch(string? ifMatch, out int version)
    {
        version = 0;
        if (string.IsNullOrWhiteSpace(ifMatch))
        {
            return Error.Invalid(
                "If-Match is required: send the ETag of the entity you read",
                [new ErrorDetail("/If-Match", "required")]);
        }

        var value = ifMatch.AsSpan().Trim();
        if (value.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
        {
            value = value[2..];
        }

        if (value is ['"', .., '"'])
        {
            value = value[1..^1];
        }

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out version) && version >= 1
            ? null
            : Error.Invalid(
                "If-Match must be the ETag this endpoint issued: the entity's version",
                [new ErrorDetail("/If-Match", "invalid")]);
    }
}
