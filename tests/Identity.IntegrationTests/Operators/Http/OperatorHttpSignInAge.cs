using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>The fake AI provider, attached to any operator host beside its own services.</summary>
internal static class OperatorHttpFakeProvider
{
    internal static IServiceCollection UseFakeProvider(this IServiceCollection services, FakeProviderHandler handler)
    {
        services.AddHttpClient("AnthropicMessagesProvider")
            .ConfigurePrimaryHttpMessageHandler(() => handler);
        services.AddHttpClient("healing-llm-key-check")
            .ConfigurePrimaryHttpMessageHandler(() => handler);
        return services;
    }
}

/// <summary>Backdates an operator's live sign-in so the fifteen-minute age rule sees an old session.</summary>
internal static class OperatorSignInAge
{
    /// <summary>
    /// Moves the operator's live session sign-in time <paramref name="age"/> into the past. The session audit
    /// trigger is a guard on the row, so the superuser lifts it for the one update.
    /// </summary>
    internal static Task AgeAsync(OperatorHttpTestHost host, string subject, TimeSpan age) =>
        host.ExecuteSuperuserSqlAsync(
            """
            set session_replication_role = replica;
            update public.platform_operator_session s
               set created_at = now() - @age
              from public.platform_operator o
             where s.operator_id = o.id and o.issuer = @issuer and o.subject = @subject and s.revoked_at is null;
            set session_replication_role = origin;
            """,
            ("age", age),
            ("issuer", OperatorHttpTestHost.Issuer),
            ("subject", subject));
}
