using System.Security.Cryptography;
using System.Text;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Identity.Login.MagicLink;

/// <summary>
/// Configuration of the e-mail sign-in link, bound from <c>Evidgate:MagicLink</c>: the pepper behind the
/// HMACs of the link token, the browser secret and the throttled address, and the version stored beside
/// every hash.
/// </summary>
/// <remarks>
/// <see cref="Pepper"/> has an internal setter, so the binder skips it; it is resolved through
/// <see cref="ISecretProvider"/> (<see cref="SecretNames.MagicLinkPepper"/>) by
/// <see cref="MagicLinkOptionsSecretPostConfigure"/>. An absent pepper is legal at boot and leaves both
/// routes answering 503; a present value must be base64 of at least 32 bytes. Messages name the key
/// only, never a value.
/// </remarks>
internal sealed class MagicLinkOptions
{
    /// <summary>Configuration section.</summary>
    public const string SectionName = "EVIDGATE:MagicLink";

    /// <summary>Base64 pepper (at least 32 bytes). Resolved through <see cref="ISecretProvider"/>, never bound.</summary>
    public string? Pepper { get; internal set; }

    /// <summary>Version stored beside every hash; bump it when the pepper rotates.</summary>
    public int PepperVersion { get; init; } = 1;
}

/// <summary>
/// The key material of the e-mail sign-in link: HMAC-SHA256 under the current pepper, with a separate derived
/// key per purpose (link token, browser secret, address) so a hash of one can never be presented as another.
/// </summary>
internal sealed class MagicLinkSecrets
{
    /// <summary>Shortest pepper this contract accepts, in bytes (256 bits of key material).</summary>
    internal const int MinKeyBytes = 32;

    private const string TokenPurpose = "evidgate.magic-link.token.v1";
    private const string BrowserPurpose = "evidgate.magic-link.browser.v1";
    private const string AddressPurpose = "evidgate.magic-link.address.v1";

    private readonly (int Version, byte[] TokenKey, byte[] BrowserKey, byte[] AddressKey)? _current;

    /// <summary>Decodes the configured pepper; an absent or malformed value leaves this instance unable to hash.</summary>
    /// <param name="options">The bound magic-link options.</param>
    public MagicLinkSecrets(IOptions<MagicLinkOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var value = options.Value;
        _current = Decode(value.Pepper) is { } pepper
            ? (value.PepperVersion, Derive(pepper, TokenPurpose), Derive(pepper, BrowserPurpose), Derive(pepper, AddressPurpose))
            : null;
    }

    /// <summary>Whether a pepper exists, i.e. the routes can hash and answer 202/204.</summary>
    public bool CanHash => _current is not null;

    /// <summary>The pepper version stored beside every hash made now.</summary>
    public int PepperVersion => _current?.Version ?? 0;

    /// <summary>HMAC-SHA256 of a link token under the token's derived key.</summary>
    /// <param name="token">The base64url token from the link fragment.</param>
    public byte[] HashToken(string token) => Hash(Create(TokenPurpose), token);

    /// <summary>HMAC-SHA256 of the browser secret held in the magic cookie.</summary>
    /// <param name="browserSecret">The cookie value (synthetic bytes are never logged).</param>
    public byte[] HashBrowser(string browserSecret) => Hash(Create(BrowserPurpose), browserSecret);

    /// <summary>HMAC-SHA256 of the normalised address, which is what the throttle row is keyed by.</summary>
    /// <param name="normalisedEmail">The address after <c>InviteEmail</c> normalisation.</param>
    public byte[] HashAddress(string normalisedEmail) => Hash(Create(AddressPurpose), normalisedEmail);

    private byte[] Create(string purpose) => purpose switch
    {
        TokenPurpose => _current?.TokenKey ?? throw NoPepper(),
        BrowserPurpose => _current?.BrowserKey ?? throw NoPepper(),
        AddressPurpose => _current?.AddressKey ?? throw NoPepper(),
        _ => throw new ArgumentOutOfRangeException(nameof(purpose)),
    };

    private static byte[] Hash(byte[] purposeKey, string value) =>
        HMACSHA256.HashData(purposeKey, Encoding.UTF8.GetBytes(value));

    // Domain separation: each purpose gets its own derived key, so a token digest, a browser digest and an
    // address digest can never collide with one another under any input. The purpose label is the HMAC message.
    private static byte[] Derive(byte[] pepper, string purpose) =>
        HMACSHA256.HashData(pepper, Encoding.UTF8.GetBytes(purpose));

    private static InvalidOperationException NoPepper() => new("no magic-link pepper is configured");

    private static byte[]? Decode(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
        {
            return null;
        }

        try
        {
            return Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

/// <summary>Resolves the magic-link pepper through <see cref="ISecretProvider"/> after the binder has run.</summary>
internal sealed class MagicLinkOptionsSecretPostConfigure : IPostConfigureOptions<MagicLinkOptions>
{
    private readonly ISecretProvider _secrets;

    /// <summary>Binds the secret provider the pepper is resolved from.</summary>
    /// <param name="secrets">The one secret seam of the platform.</param>
    public MagicLinkOptionsSecretPostConfigure(ISecretProvider secrets) => _secrets = secrets;

    /// <inheritdoc />
    public void PostConfigure(string? name, MagicLinkOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.Pepper = _secrets.GetSecret(SecretNames.MagicLinkPepper);
    }
}

/// <summary>Boot validation: a present pepper must be base64 of at least 32 bytes and the version at least 1.</summary>
internal sealed class MagicLinkOptionsValidator : IValidateOptions<MagicLinkOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, MagicLinkOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>();

        if (!string.IsNullOrWhiteSpace(options.Pepper))
        {
            try
            {
                if (Convert.FromBase64String(options.Pepper).Length < MagicLinkSecrets.MinKeyBytes)
                {
                    failures.Add($"EVIDGATE:MagicLink:Pepper must decode to at least {MagicLinkSecrets.MinKeyBytes} bytes");
                }
            }
            catch (FormatException)
            {
                failures.Add("EVIDGATE:MagicLink:Pepper is not valid base64");
            }
        }

        if (options.PepperVersion < 1)
        {
            failures.Add("EVIDGATE:MagicLink:PepperVersion must be at least 1");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
