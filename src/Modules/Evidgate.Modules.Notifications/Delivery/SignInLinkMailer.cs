using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Modules.Notifications.Templates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Notifications.Delivery;

/// <summary>
/// The one sign-in link mailer: the address is checked against the suppression list, the link is rendered from the
/// template catalogue in memory and the mail is handed to the one configured provider. Nothing about the link or
/// the address is stored or logged. A fault is thrown to the caller, which counts and logs its type only.
/// </summary>
internal sealed class SignInLinkMailer : ISignInLinkMailer
{
    private static readonly IReadOnlyDictionary<string, string> NoParameters =
        new Dictionary<string, string>(StringComparer.Ordinal);

    private readonly IOptions<NotificationOptions> _options;
    private readonly IServiceScopeFactory _scopes;
    private readonly EmailSuppressions _suppressions;
    private readonly ISecretProvider _secrets;
    private readonly IHostEnvironment _environment;

    public SignInLinkMailer(
        IOptions<NotificationOptions> options,
        IServiceScopeFactory scopes,
        EmailSuppressions suppressions,
        ISecretProvider secrets,
        IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(suppressions);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(environment);

        _options = options;
        _scopes = scopes;
        _suppressions = suppressions;

        _secrets = secrets;
        _environment = environment;
    }

    /// <inheritdoc />
    public bool IsAvailable => _options.Value.EmailEnabled && _suppressions.CanHash && SenderConfigured;

    // Read each time, like the sender does. Development captures mail; elsewhere a send needs the provider key.
    private bool SenderConfigured =>
        _environment.IsDevelopment() || !string.IsNullOrWhiteSpace(_secrets.GetSecret(SecretNames.ResendApiKey));

    /// <inheritdoc />
    public async Task<SignInLinkMailOutcome> SendAsync(
        string recipient,
        string locale,
        Uri link,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipient);
        ArgumentNullException.ThrowIfNull(link);

        // Fail closed: mail off, no suppression pepper or no configured provider means nothing is sent.
        if (!IsAvailable)
        {
            return SignInLinkMailOutcome.Failed;
        }

        if (await _suppressions.IsSuppressedAsync(recipient, cancellationToken).ConfigureAwait(false))
        {
            return SignInLinkMailOutcome.Suppressed;
        }

        var rendered = NotificationTemplateCatalog.Render(NotificationTemplates.SignInLink, locale, NoParameters, link);
        var message = new EmailMessage
        {
            Recipient = recipient,
            Subject = rendered.Subject,
            Text = rendered.Text,
            Html = rendered.Html,
        };

        await using var scope = _scopes.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<IEmailSender>();
        var result = await sender
            .SendAsync(message, Guid.NewGuid().ToString("N"), cancellationToken)
            .ConfigureAwait(false);

        return result.Outcome == EmailSendOutcome.Sent ? SignInLinkMailOutcome.Sent : SignInLinkMailOutcome.Failed;
    }
}
