namespace Evidgate.Modules.Identity.Login.MagicLink;

/// <summary>
/// The mail hand-off seam of the e-mail sign-in link. <see cref="MagicLinkMailDispatcher"/> is the production
/// implementation; a test registration may replace it to capture what would be sent, and the request route answers
/// 503 while the composed seam is unavailable.
/// </summary>
internal interface IMagicLinkMail
{
    /// <summary>Whether the seam can deliver right now; false makes the request route answer 503 before the body is read.</summary>
    ValueTask<bool> IsAvailableAsync(CancellationToken cancellationToken) => ValueTask.FromResult(true);

    /// <summary>Hands one message over; must return at once and never block the request on delivery.</summary>
    /// <param name="mail">The recipient, locale and one-time link.</param>
    void Post(MagicLinkMail mail);
}

/// <summary>
/// One sign-in link message. A sealed class, not a record, so no compiler-generated <c>ToString</c> prints the
/// recipient or the link, and <see cref="ToString"/> reveals none of them.
/// </summary>
internal sealed class MagicLinkMail
{
    /// <summary>Builds a message for the store's issued outcome.</summary>
    /// <param name="recipient">The stored address the link is sent to.</param>
    /// <param name="locale">The recipient's preferred locale (<c>vi</c> or <c>en</c>).</param>
    /// <param name="link">The one-time sign-in link, carried in the URL fragment.</param>
    public MagicLinkMail(string recipient, string locale, string link)
    {
        Recipient = recipient;
        Locale = locale;
        Link = link;
    }

    /// <summary>The address the message goes to.</summary>
    public string Recipient { get; }

    /// <summary>The language to write the message in (<c>vi</c> or <c>en</c>).</summary>
    public string Locale { get; }

    /// <summary>The one-time link; its fragment carries the token.</summary>
    public string Link { get; }

    /// <inheritdoc />
    public override string ToString() => nameof(MagicLinkMail);
}
