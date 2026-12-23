using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Authoring.Application.GeneratedScripts;

/// <summary>The exploration limits one generation session runs under, as the context route reports them.</summary>
/// <param name="Pages">Pages the session may visit.</param>
/// <param name="Steps">Steps one generated script may carry.</param>
/// <param name="Seconds">Wall-clock seconds of one session.</param>
/// <param name="DomBytes">Bytes of one captured DOM.</param>
internal sealed record ScriptGenerationCaps(int Pages, int Steps, int Seconds, int DomBytes)
{
    /// <summary>The decided defaults.</summary>
    internal static ScriptGenerationCaps Default { get; } = new(25, 200, 120, 2_097_152);
}

/// <summary>
/// The <c>EVIDGATE:Authoring:ScriptGeneration:Caps</c> configuration section. Every member defaults to
/// <see cref="ScriptGenerationCaps.Default"/>; a member stated out of range stops the host at start instead of
/// loosening a limit.
/// </summary>
internal sealed class ScriptGenerationCapsOptions
{
    /// <summary>The configuration path of the section.</summary>
    internal const string SectionName = "EVIDGATE:Authoring:ScriptGeneration:Caps";

    /// <summary>Pages the session may visit.</summary>
    public int Pages { get; set; } = ScriptGenerationCaps.Default.Pages;

    /// <summary>Steps one generated script may carry.</summary>
    public int Steps { get; set; } = ScriptGenerationCaps.Default.Steps;

    /// <summary>Wall-clock seconds of one session.</summary>
    public int Seconds { get; set; } = ScriptGenerationCaps.Default.Seconds;

    /// <summary>Bytes of one captured DOM.</summary>
    public int DomBytes { get; set; } = ScriptGenerationCaps.Default.DomBytes;

    /// <summary>The section as one caps value.</summary>
    internal ScriptGenerationCaps ToCaps() => new(Pages, Steps, Seconds, DomBytes);
}

/// <summary>The validity rule of <see cref="ScriptGenerationCaps"/>: each member has a positive range.</summary>
internal static class ScriptGenerationCapsRules
{
    /// <summary>The largest page count a session may be configured with.</summary>
    internal const int PagesCeiling = 500;

    /// <summary>The largest step cap: the stored step checks allow 200 rows.</summary>
    internal const int StepsCeiling = 200;

    /// <summary>The longest session a host may be configured with.</summary>
    internal const int SecondsCeiling = 3_600;

    /// <summary>The largest DOM budget a host may be configured with (64 MiB).</summary>
    internal const int DomBytesCeiling = 64 * 1024 * 1024;

    /// <summary>One message per member outside its range; empty when the caps are valid.</summary>
    /// <param name="caps">The caps.</param>
    internal static IEnumerable<string> Violations(ScriptGenerationCaps caps)
    {
        ArgumentNullException.ThrowIfNull(caps);

        if (caps.Pages < 1 || caps.Pages > PagesCeiling)
        {
            yield return $"Pages must be between 1 and {PagesCeiling}.";
        }

        if (caps.Steps < 1 || caps.Steps > StepsCeiling)
        {
            yield return $"Steps must be between 1 and {StepsCeiling}.";
        }

        if (caps.Seconds < 1 || caps.Seconds > SecondsCeiling)
        {
            yield return $"Seconds must be between 1 and {SecondsCeiling}.";
        }

        if (caps.DomBytes < 1 || caps.DomBytes > DomBytesCeiling)
        {
            yield return $"DomBytes must be between 1 and {DomBytesCeiling}.";
        }
    }
}

/// <summary>Refuses a caps section that states a non-positive or absurd limit, naming the section.</summary>
internal sealed class ScriptGenerationCapsOptionsValidator : IValidateOptions<ScriptGenerationCapsOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, ScriptGenerationCapsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = ScriptGenerationCapsRules.Violations(options.ToCaps())
            .Select(failure => $"{ScriptGenerationCapsOptions.SectionName}:{failure}")
            .ToList();

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

/// <summary>The caps the context route reports and the register route enforces.</summary>
/// <param name="options">The validated section.</param>
internal sealed class ScriptGenerationCapsResolver(IOptions<ScriptGenerationCapsOptions> options)
{
    private readonly Lazy<ScriptGenerationCaps> _caps = new(() => options.Value.ToCaps());

    /// <summary>The resolved caps.</summary>
    internal ScriptGenerationCaps Current => _caps.Value;
}
