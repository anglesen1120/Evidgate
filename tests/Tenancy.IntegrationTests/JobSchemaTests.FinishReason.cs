using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The job's finish reason: one closed code, only on a finished job, written once and never changed.</summary>
public sealed partial class JobSchemaTests
{
    [Fact]
    public async Task JobCheck_FinishReason_RefusesANonFinishedJobAndAnUnknownCode_ForBothRoles()
    {
        await using var world = await StartAsync();
        var f = await SeedFixturesAsync(world);
        var check = new Expected("23514", Constraint: "job_finish_reason_check");
        var final = new Expected("23514", "job_final");
        var cases = new List<RefusalCase>
        {
            Both(world, "reason on a leased job",
                $"update public.job set finish_reason = 'completed' where id = '{f.Leased}'", check),
            Both(world, "reason on a running job",
                $"update public.job set finish_reason = 'runner_error' where id = '{f.Running}'", check),
            Both(world, "unknown code on a finished job",
                $"update public.job set state = 'finished', finish_reason = 'not_a_code' where id = '{f.Leased}'",
                check),
            Both(world, "empty code on a finished job",
                $"update public.job set state = 'finished', finish_reason = '' where id = '{f.Running}'", check),
            Both(world, "reason changed on a finished job",
                $"update public.job set finish_reason = 'runner_error' where id = '{f.Finished}'", final),
        };

        await AssertRefusalsAsync(world, cases);

        await using var app = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org);
        await app.ExecuteAsync(
            $"update public.job set state = 'finished', finish_reason = 'tests_failed' where id = '{f.Leased}'");
        await app.CommitAsync();
        (await world.JobAsync(f.Leased)).State.ShouldBe("finished");
        (await world.FinishReasonAsync(f.Leased)).ShouldBe("tests_failed");
    }
}
