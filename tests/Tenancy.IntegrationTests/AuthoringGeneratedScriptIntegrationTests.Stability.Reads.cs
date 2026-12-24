using Evidgate.Modules.Authoring.Domain;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class AuthoringGeneratedScriptIntegrationTests
{
    [Fact]
    public async Task StabilityReads_SummariesAndDetail_ValuesAndPinnedHash()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var env = await SeedStabilityEnvAsync(world);
        var script = await ApproveStabilityScriptAsync(world, env, "reads");
        var unrun = await ApproveStabilityScriptAsync(world, env, "unrun");
        var finish = script.ApprovedAt.AddMinutes(5);
        _ = await QueueRunAsync(world, script, reader, finishedAt: finish);
        _ = await QueueRunAsync(world, script, reader, finishedAt: finish.AddMinutes(1));
        _ = await QueueRunAsync(world, script, reader, finishedAt: finish.AddMinutes(2));
        var first = (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull();
        first.State.ShouldBe("active");

        var excludedRun = await QueueRunAsync(world, script, reader, origin: "local", finishedAt: finish.AddMinutes(3));
        var second = (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull();
        second.Projected.ShouldBe(1);
        second.State.ShouldBe("active");

        var unknownId = Guid.CreateVersion7();
        var (summaries, detail, otherDetail) = await ReadStabilityAsync(world, world.Project, async evaluator =>
        {
            var map = await evaluator.SummariesAsync([script.ScriptId, unrun.ScriptId, unknownId], Token);
            var runs = await evaluator.DetailAsync(script.ScriptId, Token);
            var empty = await evaluator.DetailAsync(unrun.ScriptId, Token);
            return (map, runs, empty);
        });

        summaries.Count.ShouldBe(3);
        summaries[unknownId].Signal.ShouldBe("no_evidence");
        summaries[unknownId].Build.ShouldBeNull();
        summaries[unrun.ScriptId].Signal.ShouldBe("no_evidence");
        summaries[unrun.ScriptId].Build.ShouldBeNull();
        var summary = summaries[script.ScriptId];
        summary.Signal.ShouldBe("stable");
        var build = summary.Build.ShouldNotBeNull();
        build.TestCommit.ShouldBe("abcdef0");
        build.EnvironmentRevisionId.ShouldBe(env.EnvironmentRevisionId);
        build.CaseRevisionId.ShouldBe(env.CaseRevisionId);
        build.ComponentsHash.ShouldBe(ScriptStabilityClassifier.ComponentsHashOf("""{"web":"1.0"}"""));

        detail.Signal.ShouldBe("stable");
        detail.Runs.Count.ShouldBe(4);
        var newest = detail.Runs[0];
        newest.RunId.ShouldBe(excludedRun);
        newest.Outcome.ShouldBe("excluded");
        newest.Reason.ShouldBe("origin_not_ci");
        newest.RunOrigin.ShouldBe("local");
        newest.ScriptRevisionHash.ShouldBe(script.ContentHash);
        newest.FinishedAt.ShouldBe(finish.AddMinutes(3));
        foreach (var run in detail.Runs.Skip(1))
        {
            run.Outcome.ShouldBe("green");
            run.Reason.ShouldBeNull();
            run.RunOrigin.ShouldBe("ci");
            run.ScriptRevisionHash.ShouldBe(script.ContentHash);
            run.TestCommit.ShouldBe("abcdef0");
            run.EnvironmentRevisionId.ShouldBe(env.EnvironmentRevisionId);
            run.AttemptNo.ShouldBe(1);
        }

        detail.Runs.Select(run => run.FinishedAt)
            .ShouldBe(detail.Runs.Select(run => run.FinishedAt).OrderByDescending(instant => instant));

        otherDetail.Signal.ShouldBe("no_evidence");
        otherDetail.Runs.ShouldBeEmpty();
    }

    [Fact]
    public async Task StabilityReads_DetailReturnsAtMostTwentyNewestRuns()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var script = await SeedStabilityScriptAsync(world, "twenty");
        var finish = script.ApprovedAt.AddMinutes(5);
        for (var i = 0; i < 21; i++)
        {
            _ = await QueueRunAsync(world, script, reader, finishedAt: finish.AddMinutes(i));
        }

        var outcome = (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull();
        outcome.State.ShouldBe("active");
        outcome.Projected.ShouldBe(21);

        var detail = await ReadStabilityAsync(world, world.Project, evaluator => evaluator.DetailAsync(script.ScriptId, Token));
        detail.Runs.Count.ShouldBe(20);
        detail.Runs[0].FinishedAt.ShouldBe(finish.AddMinutes(20));
        detail.Runs[^1].FinishedAt.ShouldBe(finish.AddMinutes(1));
    }

    [Fact]
    public async Task StabilityReads_IsolateTenantsAndProjects()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var script = await SeedStabilityScriptAsync(world, "iso-a");
        _ = await QueueRunAsync(world, script, reader);
        var own = (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull();
        own.Projected.ShouldBe(1);

        var otherProject = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("stab-p2"));
        (await RefreshStabilityAsync(world, script.ScriptId, projectId: otherProject)).ShouldBeNull();
        var crossProject = await ReadStabilityAsync(world, otherProject, async evaluator =>
            (await evaluator.SummariesAsync([script.ScriptId], Token), await evaluator.DetailAsync(script.ScriptId, Token)));
        crossProject.Item1[script.ScriptId].Signal.ShouldBe("no_evidence");
        crossProject.Item1[script.ScriptId].Build.ShouldBeNull();
        crossProject.Item2.Signal.ShouldBe("no_evidence");
        crossProject.Item2.Runs.ShouldBeEmpty();

        var user2 = Guid.CreateVersion7();
        var org2 = await CreateOrgAsync(world.Client, user2, Unique.Slug("stab-org2"));
        var project2 = await CreateProjectAsync(world.Client, user2, org2, Unique.Slug("stab-proj2"));
        var other = world with { User = user2, Org = org2, Project = project2 };
        var otherScript = await SeedStabilityScriptAsync(other, "iso-b");
        var finish = otherScript.ApprovedAt.AddMinutes(5);
        for (var i = 0; i < 3; i++)
        {
            _ = await QueueRunAsync(other, otherScript, reader, finishedAt: finish.AddMinutes(i));
        }

        var otherOutcome = (await RefreshStabilityAsync(other, otherScript.ScriptId)).ShouldNotBeNull();
        otherOutcome.State.ShouldBe("active");
        otherOutcome.Projected.ShouldBe(3);

        (await RefreshStabilityAsync(world, otherScript.ScriptId, projectId: world.Project)).ShouldBeNull();
        var foreign = await ReadStabilityAsync(world, world.Project, async evaluator =>
            (await evaluator.SummariesAsync([otherScript.ScriptId], Token), await evaluator.DetailAsync(otherScript.ScriptId, Token)));
        foreign.Item1[otherScript.ScriptId].Signal.ShouldBe("no_evidence");
        foreign.Item2.Runs.ShouldBeEmpty();

        (await RefreshStabilityAsync(other, script.ScriptId, projectId: other.Project)).ShouldBeNull();
        var reverse = await ReadStabilityAsync(other, other.Project, async evaluator =>
            (await evaluator.SummariesAsync([script.ScriptId], Token), await evaluator.DetailAsync(script.ScriptId, Token)));
        reverse.Item1[script.ScriptId].Signal.ShouldBe("no_evidence");
        reverse.Item2.Runs.ShouldBeEmpty();

        var otherDetail = await ReadStabilityAsync(other, other.Project, evaluator => evaluator.DetailAsync(otherScript.ScriptId, Token));
        otherDetail.Signal.ShouldBe("stable");
        otherDetail.Runs.Count.ShouldBe(3);
        (await StabilityEvidenceCountAsync(world, script.ScriptId)).ShouldBe(1);
        (await StabilityEvidenceCountAsync(world, otherScript.ScriptId)).ShouldBe(3);
    }
}
