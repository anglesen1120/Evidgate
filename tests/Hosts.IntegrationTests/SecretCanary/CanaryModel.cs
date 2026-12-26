using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Hosts.IntegrationTests.SecretCanary;

/// <summary>
/// One synthetic secret value and every text and byte form it can take on disk or in a signal. The scan
/// looks for all of them, so a re-encoding (URL, base64, hex) of a leaked value is a hit too.
/// </summary>
internal sealed class Canary
{
    private const int MinFormLength = 16;

    private Canary(string secretClass, string name, string value, byte[]? keyBytes, string[]? extraForms = null)
    {
        Class = secretClass;
        Name = name;
        Value = value;
        var text = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { value };
        var bytes = new List<byte[]> { Encoding.UTF8.GetBytes(value) };
        var utf8 = Encoding.UTF8.GetBytes(value);
        text.Add(Uri.EscapeDataString(value));
        text.Add(Convert.ToBase64String(utf8).TrimEnd('='));
        text.Add(Convert.ToHexString(utf8));
        if (keyBytes is not null)
        {
            bytes.Add(keyBytes);
            text.Add(Convert.ToHexString(keyBytes));
            text.Add(Convert.ToBase64String(keyBytes).TrimEnd('='));
            text.Add(Convert.ToBase64String(keyBytes).TrimEnd('=').Replace('+', '-').Replace('/', '_'));
        }

        foreach (var extra in extraForms ?? [])
        {
            text.Add(extra);
        }

        TextForms = [.. text.Where(form => form.Length >= MinFormLength)];
        ByteForms = [.. bytes.Where(form => form.Length >= MinFormLength)];
    }

    /// <summary>The class this value belongs to (see <see cref="CanaryClasses"/>).</summary>
    internal string Class { get; }

    /// <summary>A label safe to print: never the value.</summary>
    internal string Name { get; }

    internal string Value { get; }

    /// <summary>Text forms searched case-insensitively in text, jsonb, logs, spans, metrics and bodies.</summary>
    internal IReadOnlyList<string> TextForms { get; }

    /// <summary>Raw byte forms searched in bytea columns.</summary>
    internal IReadOnlyList<byte[]> ByteForms { get; }

    /// <summary>A fresh plain-text canary the redaction shape rules do not recognise.</summary>
    internal static Canary New(string secretClass, string name) =>
        new(secretClass, name, $"canary-{secretClass}-{name}-{Guid.NewGuid():N}".Replace('_', '-'), null);

    /// <summary>A value generated elsewhere (a once-only response, a configured string).</summary>
    internal static Canary Of(string secretClass, string name, string value) => new(secretClass, name, value, null);

    /// <summary>A text secret that is also used as decoded bytes (a base64 signing key).</summary>
    internal static Canary OfKey(string secretClass, string name, string value, byte[] keyBytes) =>
        new(secretClass, name, value, keyBytes);

    /// <summary>Key material: the configured base64 string plus the bytes, hex and base64url forms it decodes to.</summary>
    internal static Canary Key(string secretClass, string name)
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return new(secretClass, name, Convert.ToBase64String(bytes), bytes);
    }

    /// <summary>
    /// A PEM private key: the body as one string, and each body line on its own (a log that wraps or splits the
    /// key still shows a whole line), in plain and JSON-escaped newline forms.
    /// </summary>
    internal static Canary Pem(string secretClass, string name, string pem)
    {
        var lines = pem.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith("-----", StringComparison.Ordinal))
            .ToArray();

        return new(secretClass, name, string.Concat(lines), null, lines);
    }

    public override string ToString() => $"{Class}/{Name}";
}

/// <summary>One answer the host gave, kept so no body, header or error text escapes the scan.</summary>
internal sealed class Reply(string label, HttpMethod method, string path, HttpStatusCode status, string body, string headers)
{
    internal string Label { get; } = label;

    internal string Request { get; } = method + " " + path;

    internal HttpStatusCode Status { get; } = status;

    /// <summary>The entity tag of the answer, quoted, when it has one.</summary>
    internal string? ETag { get; init; }

    /// <summary>The raw Set-Cookie lines. Never scanned as a header: a session cookie is the one thing a sign-in must return.</summary>
    internal IReadOnlyList<string> SetCookies { get; init; } = [];

    internal string Body { get; } = body;

    /// <summary>Response headers other than Set-Cookie (a session cookie is the one thing a sign-in must return).</summary>
    internal string Headers { get; } = headers;

    /// <summary>Canary names this answer legitimately carries once: the response that issues a generated secret.</summary>
    internal HashSet<string> Issues { get; } = new(StringComparer.Ordinal);

    internal bool Is(HttpStatusCode expected) => Status == expected;

    /// <summary>A string member of a JSON object body (nested by path), or null (not JSON, no such member).</summary>
    internal string? Text(params string[] path)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(Body);
            var node = document.RootElement;
            foreach (var member in path)
            {
                if (node.ValueKind != System.Text.Json.JsonValueKind.Object || !node.TryGetProperty(member, out node))
                {
                    return null;
                }
            }

            return node.ValueKind == System.Text.Json.JsonValueKind.String ? node.GetString() : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>The value of a cookie the answer set (kept out of <see cref="Headers"/>), or null.</summary>
    internal string? SetCookie(string name)
    {
        foreach (var line in SetCookies)
        {
            if (line.StartsWith(name + "=", StringComparison.Ordinal))
            {
                var end = line.IndexOf(';', StringComparison.Ordinal);

                return line[(name.Length + 1)..(end < 0 ? line.Length : end)];
            }
        }

        return null;
    }

    /// <summary>The error code of a refusal body (<c>error.code</c>), or null.</summary>
    internal string? ErrorCode()
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(Body);

            return document.RootElement.TryGetProperty("error", out var error)
                && error.TryGetProperty("code", out var code)
                    ? code.GetString()
                    : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    public override string ToString() => $"{Label}: {Request} -> {(int)Status}";
}

/// <summary>Everything the planters registered: the values, the answers and the proof each class was planted.</summary>
internal sealed class CanaryLedger
{
    private readonly ConcurrentDictionary<string, Canary> _canaries = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<Reply> _replies = new();
    private readonly ConcurrentDictionary<string, string> _proven = new(StringComparer.Ordinal);

    internal IReadOnlyCollection<Canary> Canaries => [.. _canaries.Values];

    internal IReadOnlyList<Reply> Replies => [.. _replies];

    /// <summary>Class to the evidence line the planter recorded (what row or fake call shows the plant happened).</summary>
    internal IReadOnlyDictionary<string, string> Proven => _proven;

    /// <summary>Planters that threw: one failing plant must not hide what the others prove, so it is reported by a test instead.</summary>
    internal ConcurrentQueue<string> Failures { get; } = new();

    /// <summary>Error-level log lines of the host while planting (a 500 is a defect even when nothing leaked).</summary>
    internal ConcurrentQueue<string> HostErrors { get; } = new();

    internal Canary Register(Canary canary)
    {
        if (!_canaries.TryAdd(canary.ToString(), canary))
        {
            throw new InvalidOperationException($"canary {canary} is registered twice");
        }

        return canary;
    }

    internal void Add(Reply reply) => _replies.Enqueue(reply);

    internal void Prove(string secretClass, string evidence) => _proven[secretClass] = evidence;
}

/// <summary>The secret classes a route can set, and the ones that cannot be reached with the reason.</summary>
internal static class CanaryClasses
{
    internal const string AiKey = "ai-provider-key";
    internal const string MailKey = "mail-provider-key";
    internal const string SignInSecret = "signin-client-secret";
    internal const string TrackerTokens = "tracker-tokens";
    internal const string WebhookSecret = "webhook-signing-secret";
    internal const string IngestToken = "ingest-token";
    internal const string ApiToken = "project-api-token";
    internal const string ReportShare = "report-share-token";
    internal const string ServiceIdentity = "service-identity-key";
    internal const string AgentToken = "agent-token";
    internal const string HostedWorker = "hosted-worker-key";
    internal const string InviteToken = "invite-token";
    internal const string MagicLink = "magic-link";
    internal const string SessionCookie = "session-cookie";
    internal const string OperatorSession = "operator-session";
    internal const string SecretRef = "customer-secret-ref";

    /// <summary>Every class the scan must have proven planted, or named in <see cref="Unreachable"/>.</summary>
    internal static readonly string[] Required =
    [
        AiKey, MailKey, SignInSecret, TrackerTokens, WebhookSecret, IngestToken, ApiToken, ReportShare,
        ServiceIdentity, AgentToken, HostedWorker, InviteToken, MagicLink, SessionCookie, OperatorSession, SecretRef,
    ];

    /// <summary>Classes a planter could not reach, each with its reason; empty when everything was planted.</summary>
    internal static readonly Dictionary<string, string> Unreachable = new(StringComparer.Ordinal);
}
