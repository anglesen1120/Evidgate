using Corvus.Json.Validator;

namespace Evidgate.Modules.Healing.Application;

internal sealed partial class HealingLlmGateway
{
    /// <summary>The answer rules one invocation applies: the declared response schema and the caller's structure check.</summary>
    private sealed record AnswerCheck(JsonSchema? Schema, Func<string, bool>? Caller, Action<string>? Observer)
    {
        /// <summary>Tells the observer about refused content; its failure must not leave the credit hold unsettled.</summary>
        internal void Refused(string? content)
        {
            if (Observer is null || content is null)
            {
                return;
            }

            try
            {
                Observer(content);
            }
            catch
            {
                // An observer only watches.
            }
        }

        /// <summary>
        /// Whether <paramref name="content"/> is an answer the caller can use: valid against the declared schema and
        /// permitted by its own pure check. A throwing check cannot use the answer either, and letting it escape after
        /// the provider was called would leave the credit hold unsettled.
        /// </summary>
        internal bool Accepts(string? content)
        {
            if (!HealingLlmResponseSchema.Accepts(Schema, content))
            {
                return false;
            }

            if (Caller is null)
            {
                return true;
            }

            try
            {
                return Caller(content!);
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// The credit one call holds before the provider is reached, computed from the same estimate and attempt
    /// allowance the gateway reserves, so a preflight answer cannot disagree with what the invoke path will demand.
    /// </summary>
    internal long CallReserveMicro(string? model) => ReserveMicro(catalog.QuoteMicroOf(model));
}
