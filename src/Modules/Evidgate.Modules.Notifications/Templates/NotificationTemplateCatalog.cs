using System.Globalization;
using Evidgate.Modules.Notifications.Contracts;

namespace Evidgate.Modules.Notifications.Templates;

/// <summary>The words of every mail, in each language, and the rules for the values put into them.</summary>
internal static class NotificationTemplateCatalog
{
    internal const string LinkParameter = "link";

    private const string LocaleVietnamese = "vi";
    private const string LocaleEnglish = "en";

    private static readonly TemplateDefinition InviteDefinition = new(
        RequiresLink: true,
        PrintedParameters: [NotificationParameters.OrganizationName, NotificationParameters.ExpiresAt]);

    private static readonly TemplateDefinition SignInLinkDefinition = new(RequiresLink: true, PrintedParameters: []);

    private static readonly TemplateDefinition SupportGrantDefinition = new(
        RequiresLink: false,
        PrintedParameters: [NotificationParameters.OrganizationName, NotificationParameters.ExpiresAt]);

    private static readonly TemplateDefinition SupportGrantRequestedDefinition = new(
        RequiresLink: false,
        PrintedParameters:
        [
            NotificationParameters.OrganizationName,
            NotificationParameters.Scopes,
            NotificationParameters.ExpiresAt,
        ]);

    private static readonly TemplateDefinition SupportGrantExpiredDefinition = new(
        RequiresLink: false,
        PrintedParameters: [NotificationParameters.OrganizationName, NotificationParameters.ExpiresAt]);

    private static readonly TemplateDefinition QuotaWarningDefinition = new(
        RequiresLink: false,
        PrintedParameters:
        [
            NotificationParameters.OrganizationName,
            NotificationParameters.Metric,
            NotificationParameters.UsedPercent,
            NotificationParameters.Period,
        ]);

    /// <summary>Whether a template carries a link that must be resolved at send time.</summary>
    /// <exception cref="ArgumentException">The template is unknown.</exception>
    internal static bool RequiresLink(string template) =>
        Definition(template).RequiresLink;

    /// <summary>The values a template prints, so a request without one is refused before it is stored.</summary>
    /// <exception cref="ArgumentException">The template is unknown.</exception>
    internal static IReadOnlyList<string> PrintedParameters(string template) =>
        Definition(template).PrintedParameters;

    /// <summary>The copy of one template in one language.</summary>
    /// <exception cref="ArgumentException">The template or the locale is unknown.</exception>
    internal static TemplateCopy CopyFor(string template, string locale) =>
        Copy(template, locale);

    /// <summary>
    /// Renders one mail. Values are cleaned for a single line, or cleaned and HTML-encoded, and substituted in one
    /// pass: a value that itself reads <c>{link}</c> stays literal text. The link of an invite must be an absolute
    /// <c>https</c> URI; a missing value, an unknown placeholder or a missing invite link throws.
    /// </summary>
    /// <param name="template">One of <see cref="NotificationTemplates"/>.</param>
    /// <param name="locale"><c>vi</c> or <c>en</c>.</param>
    /// <param name="parameters">Allowlisted scalars; an unprinted parameter is accepted and left out.</param>
    /// <param name="link">The link rendered into a template that carries one.</param>
    internal static RenderedEmail Render(
        string template,
        string locale,
        IReadOnlyDictionary<string, string> parameters,
        Uri? link)
    {
        ArgumentNullException.ThrowIfNull(parameters);

        var definition = Definition(template);
        var copy = Copy(template, locale);
        var cleaned = CleanedValues(definition, parameters, link, locale);

        var text = TemplateSubstitution.Apply(copy.Text, cleaned);
        var html = TemplateSubstitution.Apply(copy.Html, MarkupValues(definition, cleaned, link));
        var subject = TemplateSubstitution.Apply(copy.Subject, cleaned);

        return new RenderedEmail(subject, text, html);
    }

    private static Dictionary<string, string> CleanedValues(
        TemplateDefinition definition,
        IReadOnlyDictionary<string, string> parameters,
        Uri? link,
        string locale)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in definition.PrintedParameters)
        {
            var value = Value(parameters, name);
            values[name] = name == NotificationParameters.Scopes
                ? SupportGrantScopes.Describe(locale, value)
                : TemplateSubstitution.Clean(value);
        }

        if (definition.RequiresLink)
        {
            values[LinkParameter] = LinkText(link);
        }

        return values;
    }

    private static Dictionary<string, string> MarkupValues(
        TemplateDefinition definition,
        Dictionary<string, string> cleaned,
        Uri? link)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in definition.PrintedParameters)
        {
            values[name] = TemplateSubstitution.EncodeMarkup(cleaned[name]);
        }

        if (definition.RequiresLink)
        {
            values[LinkParameter] = TemplateSubstitution.EncodeMarkup(LinkText(link));
        }

        return values;
    }

    private static string Value(IReadOnlyDictionary<string, string> parameters, string name)
    {
        if (!parameters.TryGetValue(name, out var value) || string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"the template requires a value for '{name}'", nameof(parameters));
        }

        return name == NotificationParameters.ExpiresAt ? ReadableInstant(value) : value;
    }

    private static string LinkText(Uri? link)
    {
        if (link is null)
        {
            throw new ArgumentException("the mail needs its link", nameof(link));
        }

        if (!link.IsAbsoluteUri || link.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(link.Host))
        {
            throw new ArgumentException("the link must be an absolute https URI", nameof(link));
        }

        return link.AbsoluteUri;
    }

    /// <summary>An instant as the mail shows it; a value that is not an instant is shown as given.</summary>
    private static string ReadableInstant(string value)
    {
        return DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var instant)
            ? instant.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture)
            : value;
    }

    private static TemplateDefinition Definition(string template)
    {
        return template switch
        {
            NotificationTemplates.Invite => InviteDefinition,
            NotificationTemplates.SignInLink => SignInLinkDefinition,
            NotificationTemplates.SupportGrant => SupportGrantDefinition,
            NotificationTemplates.SupportGrantRequested => SupportGrantRequestedDefinition,
            NotificationTemplates.SupportGrantExpired => SupportGrantExpiredDefinition,
            NotificationTemplates.QuotaWarning => QuotaWarningDefinition,
            _ => throw new ArgumentException("unknown notification template", nameof(template)),
        };
    }

    private static TemplateCopy Copy(string template, string locale)
    {
        // Not in All: the sign-in link is rendered from memory and never stored (see NotificationTemplates.SignInLink).
        if (template != NotificationTemplates.SignInLink
            && !NotificationTemplates.All.Contains(template, StringComparer.Ordinal))
        {
            throw new ArgumentException("unknown notification template", nameof(template));
        }

        return locale switch
        {
            LocaleVietnamese => VietnameseCopy.For(template),
            LocaleEnglish => EnglishCopy.For(template),
            _ => throw new ArgumentException("unknown notification locale", nameof(locale)),
        };
    }

    private sealed record TemplateDefinition(bool RequiresLink, IReadOnlyList<string> PrintedParameters);
}
