using Evidgate.Modules.Healing.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The authoring run terminal shape for a model the installed catalog no longer supports.</summary>
[Trait("Category", "Docker")]
public sealed class AiCallAdmissionAuthoringRunTests(PostgresTenancyFixture fixture)
    : AuthoringGenerationTestBase(fixture)
{
    [Fact]
    public async Task QueuedRun_ModelNotSupported_EndsBlockedWithAiModelNotSupported()
    {
        await using var world = await SeedWorldAsync(spy => spy.Refusal = AuthoringLlmRefusal.ModelNotSupported);
        try
        {
            var started = await StartAsync(world);
            await RunAsync(world, started.Value!.GenerationId);

            world.Spy.InvokeCalls.ShouldBe(1);
            (await ItemsAsync(world)).ShouldBe(0);
            (await CountAsync(
                world,
                $"""
                 select count(*)::int
                   from public.authoring_generation
                  where org_id = '{world.Org:D}' and state = 'blocked' and outcome_code = 'error'
                    and error ->> 'code' = 'ai_model_not_supported' and ai_run_id is null and cost_micro = 0
                 """)).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }
}
