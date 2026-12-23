using Evidgate.Modules.Authoring.Application.GeneratedScripts;
using Evidgate.Modules.Authoring.Application.Intake;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Authoring;

/// <summary>The module's boot-time options check, called by each host before it starts serving.</summary>
internal static class AuthoringOptionsValidation
{
    /// <summary>
    /// Materialises the module's validated options, so an out-of-range value refuses the boot with one named line
    /// instead of the host's start-failure stack trace.
    /// </summary>
    /// <param name="services">The built host's service provider.</param>
    /// <exception cref="OptionsValidationException">A limit is invalid; the message names its key.</exception>
    public static void ValidateAuthoringOptions(this IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        _ = services.GetRequiredService<IOptions<IntakeCapsOptions>>().Value;
        _ = services.GetRequiredService<IOptions<ScriptGenerationCapsOptions>>().Value;
    }
}
