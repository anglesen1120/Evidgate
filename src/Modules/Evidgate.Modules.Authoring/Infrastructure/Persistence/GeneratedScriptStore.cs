using System.Text.Json;
using Evidgate.Modules.Authoring.Application.GeneratedScripts;

namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>The SQL payloads of the generated script writes: step rows and the pre-action check document.</summary>
internal static class GeneratedScriptStore
{
    /// <summary>
    /// One JSON array of step rows for <see cref="GeneratedScriptSql.InsertSteps"/>: each row gets its own server id and
    /// the parent script's project, and a bound step's check is the all-true document the table requires.
    /// </summary>
    /// <param name="steps">The validated step bindings of the request.</param>
    internal static string StepsJson(IReadOnlyList<GeneratedScriptStepInput> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);

        var rows = steps.Select(step => new
        {
            id = Guid.CreateVersion7(),
            step_no = step.No,
            binding_state = step.BindingState,
            binding_source = step.Source,
            reason = step.Reason,
            locator_strategy = step.LocatorStrategy,
            locator_value = step.LocatorValue,
            locator_name = step.LocatorName,
            pre_action_check = string.Equals(step.BindingState, "bound", StringComparison.Ordinal)
                ? new { exists = true, unique = true, visible = true, enabled = true }
                : null,
        });

        return JsonSerializer.Serialize(rows);
    }
}
