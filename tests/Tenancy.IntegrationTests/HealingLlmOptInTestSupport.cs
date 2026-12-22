using Evidgate.BuildingBlocks.Persistence.Tenancy;
using NSubstitute;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Seeds and stubs the tenant's active AI consent so the gateway cases that exercise later guards keep their setup:
/// the consent is read before every reserve and again before every send, so a world without one is refused first.
/// </summary>
internal static class HealingLlmOptInTestSupport
{
    /// <summary>The scope a consent covers for every project of the org.</summary>
    internal const string AllProjectsScope = """{"all": true}""";

    /// <summary>
    /// Inserts an active consent for <paramref name="provider"/> as the owner, with two distinct admin ids as the
    /// database rule requires, and returns its id.
    /// </summary>
    /// <param name="ownerConnectionString">The owner connection the seed runs on.</param>
    /// <param name="orgId">The org that consents.</param>
    /// <param name="provider">The configured destination the consent names.</param>
    internal static async Task<Guid> SeedActiveOptInAsync(
        string ownerConnectionString,
        Guid orgId,
        string provider)
    {
        var id = Guid.CreateVersion7();
        await using var seed = await TenantScope.BeginAsync(ownerConnectionString);
        await seed.ExecuteAsync(
            """
            insert into public.healing_optin
              (id, org_id, provider, state, scope, requested_by, requested_at, requested_expires_at,
               approved_by, approved_at, test_data_only_acknowledged)
            values
              (@id, @org_id, @provider, 'active', @scope::jsonb, @requested_by, now() - interval '1 hour',
               now() + interval '30 days', @approved_by, now(), true)
            """,
            ("id", id),
            ("org_id", orgId),
            ("provider", provider),
            ("scope", AllProjectsScope),
            ("requested_by", Guid.NewGuid()),
            ("approved_by", Guid.NewGuid()));
        await seed.CommitAsync();
        return id;
    }

    /// <summary>Answers the substituted tenant database with an active consent for every live read.</summary>
    /// <param name="db">The substituted database of a DB-less gateway case.</param>
    internal static void StubActiveOptIn(this ITenantDb db)
    {
        var optinId = Guid.CreateVersion7();
        db.QuerySingleOrDefaultAsync<Guid?>(
                Arg.Any<string>(), Arg.Any<object?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<Guid?>(optinId));
    }
}
