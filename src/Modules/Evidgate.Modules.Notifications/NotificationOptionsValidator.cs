using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Notifications;

/// <summary>
/// Refuses the boot when mail is switched on outside Development and the deployment cannot send a well made mail:
/// no sender, a malformed sender with a control character, or no public base URL to build links from. Messages name
/// the key, never its value.
/// </summary>
internal sealed class NotificationOptionsValidator(IConfiguration configuration, IHostEnvironment environment)
    : IValidateOptions<NotificationOptions>
{
    internal const string PublicBaseUrlKey = "EVIDGATE:Login:PublicBaseUrl";

    public ValidateOptionsResult Validate(string? name, NotificationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!options.EmailEnabled || environment.IsDevelopment())
        {
            return ValidateOptionsResult.Success;
        }

        if (!NotificationValidation.IsValidSender(options.From))
        {
            return ValidateOptionsResult.Fail(
                "EVIDGATE__NOTIFICATIONS__FROM must be set to a bare address or `Name <address>` without control "
                + "characters while EVIDGATE__NOTIFICATIONS__EMAILENABLED is true outside Development");
        }

        if (!NotificationValidation.IsValidBaseUrl(configuration[PublicBaseUrlKey]))
        {
            return ValidateOptionsResult.Fail(
                "EVIDGATE:Login:PublicBaseUrl must be set to an absolute http(s) URL while "
                + "EVIDGATE__NOTIFICATIONS__EMAILENABLED is true outside Development");
        }

        return ValidateOptionsResult.Success;
    }
}
