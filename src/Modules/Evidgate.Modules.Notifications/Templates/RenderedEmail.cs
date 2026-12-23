namespace Evidgate.Modules.Notifications.Templates;

/// <summary>One mail as written for one recipient. It may carry a single-use link, so it prints no content.</summary>
/// <param name="Subject">One line, no control characters.</param>
/// <param name="Text">The plain-text part.</param>
/// <param name="Html">The HTML part: no remote resource, no script.</param>
internal sealed record RenderedEmail(string Subject, string Text, string Html)
{
    /// <summary>Keeps the body and the link out of any log that formats the mail.</summary>
    public override string ToString() => nameof(RenderedEmail);
}

/// <summary>The words of one template in one language; <c>{name}</c> marks a value.</summary>
internal sealed record TemplateCopy(string Subject, string Text, string Html);
