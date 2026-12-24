using System.Text.Json;

namespace Evidgate.Modules.Ingestion.Contracts;

/// <summary>
/// The closed shape of <c>ext.failed_locator</c> on a <c>test.finished</c> event
/// (<c>contracts/adapter/playwright-mapping.md</c>). Ingest validates a producer's member with it before storing, and
/// a consumer of the stored event validates it again. Both text members are untrusted, so <see cref="ToString"/>
/// prints the type only.
/// </summary>
/// <param name="Strategy">How the element was looked up.</param>
/// <param name="Value">The lookup value; for <c>role</c> the ARIA role.</param>
/// <param name="Name">The accessible name of a <c>role</c> lookup, or null.</param>
/// <param name="Action">The action or matcher that failed, or null.</param>
/// <param name="Match">How many elements the lookup resolved to (<c>none</c>, <c>one</c>, <c>many</c>), or null.</param>
public sealed record FailedLocator(string Strategy, string Value, string? Name, string? Action, string? Match)
{
    /// <summary>The <c>ext</c> key.</summary>
    public const string Key = "failed_locator";

    /// <summary>Longest accepted <c>value</c>, in UTF-16 units.</summary>
    public const int ValueMaxLength = 512;

    /// <summary>Longest accepted <c>name</c>, in UTF-16 units.</summary>
    public const int NameMaxLength = 256;

    private static readonly string[] ActionNames =
    [
        "click", "dblclick", "tap", "fill", "press", "pressSequentially", "type", "check",
        "uncheck", "setChecked", "selectOption", "selectText", "setInputFiles", "hover",
        "focus", "blur", "clear", "dragTo", "scrollIntoViewIfNeeded", "waitFor",
        "waitForElementState", "textContent", "innerText", "innerHTML", "inputValue",
        "getAttribute", "isChecked", "isDisabled", "isEditable", "isEnabled", "isHidden",
        "isVisible", "boundingBox", "screenshot", "evaluate", "dispatchEvent", "ariaSnapshot",
        "toBeAttached", "toBeChecked", "toBeDisabled", "toBeEditable", "toBeEmpty",
        "toBeEnabled", "toBeFocused", "toBeHidden", "toBeInViewport", "toBeVisible",
        "toContainClass", "toContainText", "toHaveAccessibleDescription",
        "toHaveAccessibleErrorMessage", "toHaveAccessibleName", "toHaveAttribute",
        "toHaveClass", "toHaveCount", "toHaveCSS", "toHaveId", "toHaveJSProperty",
        "toHaveRole", "toHaveScreenshot", "toHaveText", "toHaveValue", "toHaveValues",
        "toMatchAriaSnapshot",
    ];

    private static readonly HashSet<string> ActionSet = new(ActionNames, StringComparer.Ordinal);

    /// <summary>The closed action and matcher list, the same one the reporter and the mapping doc carry.</summary>
    public static IReadOnlyList<string> Actions => ActionNames;

    /// <inheritdoc />
    public override string ToString() => nameof(FailedLocator);

    /// <summary>A C0 or C1 control (ESC, NUL and DEL included) or a bidirectional-text control.</summary>
    public static bool IsForbiddenChar(char c) =>
        char.IsControl(c)
        || c is '\u061C' or '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');

    /// <summary>The member, or null when it is anything but the closed shape.</summary>
    public static FailedLocator? TryRead(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? strategy = null, text = null, name = null, action = null, match = null;
        foreach (var member in value.EnumerateObject())
        {
            // A null, a non-string or a repeated key is not one of the wire's shapes.
            if (ReadString(member.Value) is not { } read)
            {
                return null;
            }

            switch (member.Name)
            {
                case "strategy" when strategy is null: strategy = read; break;
                case "value" when text is null: text = read; break;
                case "name" when name is null: name = read; break;
                case "action" when action is null: action = read; break;
                case "match" when match is null: match = read; break;
                default: return null;
            }
        }

        var valid = strategy is "role" or "label" or "testid" or "text" or "css" or "xpath" or "other"
            && IsBoundedText(text, ValueMaxLength)
            && (strategy != "role" || text!.All(char.IsAsciiLetterLower))
            && (name is null || (strategy == "role" && IsBoundedText(name, NameMaxLength)))
            && (action is null || ActionSet.Contains(action))
            && match is null or "none" or "one" or "many";
        return valid ? new FailedLocator(strategy!, text!, name, action, match) : null;
    }

    private static string? ReadString(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        try
        {
            return element.GetString();
        }
        catch (InvalidOperationException)
        {
            // System.Text.Json refuses to transcode an unpaired surrogate escape.
            return null;
        }
    }

    private static bool IsBoundedText(string? text, int max)
    {
        if (text is null || text.Length < 1 || text.Length > max)
        {
            return false;
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (IsForbiddenChar(c) || char.IsLowSurrogate(c))
            {
                return false;
            }

            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1]))
                {
                    return false;
                }

                i++;
            }
        }

        return true;
    }
}
