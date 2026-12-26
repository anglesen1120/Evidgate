using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Agents;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.GeneratedScripts;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Evidgate.Modules.Orchestrator.Application.Hosted;
using Evidgate.Modules.Orchestrator.Application.Jobs;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Evidgate.Modules.Orchestrator.Endpoints;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Npgsql;
using Shouldly;
using Xunit;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace Tenancy.IntegrationTests;

/// <summary>What the hosted claim and the job token refuse, without a database.</summary>
public sealed class HostedClaimRuleTests
{
    private static readonly Guid Worker = Guid.CreateVersion7();

    private static readonly HostedJobBinding Binding = new(
        Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), 2, Guid.CreateVersion7(), "sha256:pinned");

    private static readonly HostedCandidate First = new(Guid.CreateVersion7(), Guid.CreateVersion7());

    private static readonly HostedCandidate Second = new(Guid.CreateVersion7(), Guid.CreateVersion7());

    [Fact]
    public async Task Race_ALostCandidate_IsFollowedByTheNext_AndTheFirstWinStops()
    {
        var tried = new List<HostedCandidate>();

        var answer = await RaceAsync(candidate =>
        {
            tried.Add(candidate);
            return Answer(candidate == Second ? Job(candidate.JobId) : null);
        });

        answer.Value.Job!.JobId.ShouldBe(Second.JobId);
        tried.ShouldBe([First, Second]);
    }

    [Fact]
    public async Task Race_EveryCandidateLost_IsAnEmptyQueue()
    {
        var answer = await RaceAsync(_ => Answer(null));

        answer.IsSuccess.ShouldBeTrue();
        answer.Value.Job.ShouldBeNull();
    }

    [Fact]
    public async Task Race_AKeyConflict_ReadsTheCandidatesOnceMore()
    {
        var reads = 0;
        var answer = await HostedClaimRace.RunAsync(
            _ =>
            {
                reads++;
                return ValueTask.FromResult<IReadOnlyList<HostedCandidate>>([First]);
            },
            (candidate, _) => reads == 1 ? throw KeyTaken(HostedClaimRace.ClaimKeyIndex) : Answer(Job(candidate.JobId)),
            TestContext.Current.CancellationToken);

        reads.ShouldBe(2);
        answer.Value.Job!.JobId.ShouldBe(First.JobId);
    }

    [Fact]
    public async Task Race_ARepeatedKeyConflict_IsNeverAnError_AndAnotherViolationIs()
    {
        var repeated = await RaceAsync(_ => throw KeyTaken(HostedClaimRace.ClaimKeyIndex));

        repeated.Value.Job.ShouldBeNull();
        await Should.ThrowAsync<PostgresException>(
            () => RaceAsync(_ => throw KeyTaken("another_index")).AsTask());
    }

    [Fact]
    public async Task Race_ARefusal_IsAnsweredAsItIs()
    {
        var tried = 0;

        var answer = await RaceAsync(_ =>
        {
            tried++;
            return ValueTask.FromResult(Result.Failure<HostedJobClaimDto>(JobRules.NotAHostedWorker));
        });

        answer.Error.ShouldBe(JobRules.NotAHostedWorker);
        tried.ShouldBe(1);
    }

    [Fact]
    public async Task Endpoint_AdmissionOff_AnswersAnEmptyQueueWithoutLookingForAJob()
    {
        var answer = await EndpointAsync(RequestPrincipal.HostedWorker(Worker, [Permissions.Job.Claim]), "k");

        answer.IsSuccess.ShouldBeTrue();
        answer.Value.Job.ShouldBeNull();
    }

    [Fact]
    public async Task Endpoint_AnyOtherCaller_IsForbidden_AndAWorkerWithoutAKeyIsRefused()
    {
        var token = RequestPrincipal.ForHostedJob(Worker, Binding, [Permissions.Job.Execute]);

        var jobToken = await EndpointAsync(token, "k");
        var agent = await EndpointAsync(RequestPrincipal.Service(null, [Permissions.Job.Claim]), "k");
        var keyless = await EndpointAsync(RequestPrincipal.HostedWorker(Worker, [Permissions.Job.Claim]), null);

        jobToken.Error.ShouldBe(JobRules.NotAHostedWorker);
        agent.Error.ShouldBe(JobRules.NotAHostedWorker);
        keyless.Error!.Status.ShouldBe(StatusCodes.Status400BadRequest);
    }

    [Fact]
    public async Task JobAccess_AnotherRunOrJobThanTheTokens_IsAbsentWithoutARead()
    {
        var db = Substitute.For<ITenantDb>();
        var access = new AgentJobAccess(db, Scopes());
        var holder = new JobHolder(Worker, Binding);
        var token = TestContext.Current.CancellationToken;

        (await access.FindByIdAsync(holder, Guid.CreateVersion7(), Binding.JobId, token)).ShouldBeNull();
        (await access.FindByIdAsync(holder, Binding.RunId, Guid.CreateVersion7(), token)).ShouldBeNull();
        (await access.FindByShardAsync(holder, Guid.CreateVersion7(), "shard-1", token)).ShouldBeNull();

        db.ReceivedCalls().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Revision_AnotherProjectOrScriptThanTheTokens_IsNotFound(bool sameProject, bool sameScript)
    {
        var jobs = Substitute.For<IAgentJobAccess>();
        var query = new GetApprovedScriptRevisionQuery(
            sameProject ? Binding.ProjectId : Guid.CreateVersion7(),
            sameScript ? Binding.ScriptId : Guid.CreateVersion7());

        var answer = await RevisionAsync(query, jobs, Substitute.For<ITenantDb>());

        answer.Error!.Code.ShouldBe(ApiErrorCode.NotFound);
        jobs.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task Revision_WithoutALiveLease_IsStale_AndAnUnheldJobIsNotFound()
    {
        var query = new GetApprovedScriptRevisionQuery(Binding.ProjectId, Binding.ScriptId);
        var db = Substitute.For<ITenantDb>();

        var stale = await RevisionAsync(query, Jobs(liveEpoch: null), db);
        var unheld = await RevisionAsync(query, Substitute.For<IAgentJobAccess>(), db);

        stale.Error.ShouldBe(AgentJobErrors.StaleLease);
        unheld.Error!.Code.ShouldBe(ApiErrorCode.NotFound);
        db.ReceivedCalls().ShouldBeEmpty();
    }

    [Theory]
    [InlineData("sha256:pinned", true)]
    [InlineData("sha256:other", false)]
    public async Task Revision_IsReadOnlyWhileItIsThePinnedOne(string approved, bool readable)
    {
        var db = Substitute.For<ITenantDb>();
        db.ScalarAsync<int?>(Arg.Any<string>(), Arg.Any<object?>(), Arg.Any<CancellationToken>())
            .Returns(1);
        db.QuerySingleOrDefaultAsync<ApprovedRevisionContentRow>(
                Arg.Any<string>(), Arg.Any<object?>(), Arg.Any<CancellationToken>())
            .Returns(new ApprovedRevisionContentRow { ContentHash = approved, Content = "text" });
        var query = new GetApprovedScriptRevisionQuery(Binding.ProjectId, Binding.ScriptId);

        var answer = await RevisionAsync(query, Jobs(Binding.Epoch), db);

        answer.IsSuccess.ShouldBe(readable);
    }

    private static ValueTask<Result<HostedJobClaimDto>> Answer(HostedClaimedJobDto? job) =>
        ValueTask.FromResult(Result.Success(new HostedJobClaimDto(job)));

    private static HostedClaimedJobDto Job(Guid jobId) => new(
        jobId, Guid.CreateVersion7(), 1, DateTimeOffset.UnixEpoch, 10, "{}", "shard-1", 1, "sha256:manifest", [], 0,
        "sha256:spec", Binding.ProjectId, Binding.ScriptId, "token", DateTimeOffset.UnixEpoch);

    private static ValueTask<Result<HostedJobClaimDto>> RaceAsync(
        Func<HostedCandidate, ValueTask<Result<HostedJobClaimDto>>> claim) =>
        HostedClaimRace.RunAsync(
            _ => ValueTask.FromResult<IReadOnlyList<HostedCandidate>>([First, Second]),
            (candidate, _) => claim(candidate),
            TestContext.Current.CancellationToken);

    private static PostgresException KeyTaken(string constraint) => new(
        "duplicate key", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation, constraintName: constraint);

    // No dispatcher: every answer here is given before a job is looked for.
    private static Task<Result<HostedJobClaimDto>> EndpointAsync(IRequestPrincipal principal, string? key)
    {
        var context = new DefaultHttpContext();
        if (key is not null)
        {
            context.Request.Headers["Idempotency-Key"] = key;
        }

        var principals = Substitute.For<IRequestPrincipalAccessor>();
        principals.Current.Returns(principal);
        return HostedClaimEndpoints.ClaimAsync(
            context, principals, MsOptions.Create(new HostedRunOptions()), dispatcher: null!,
            NullLoggerFactory.Instance, TestContext.Current.CancellationToken);
    }

    private static ITenantScopeAccessor Scopes()
    {
        var scopes = Substitute.For<ITenantScopeAccessor>();
        var scope = Substitute.For<ITenantScope>();
        scope.OrgId.Returns(Guid.CreateVersion7());
        scopes.Require().Returns(scope);
        return scopes;
    }

    private static IAgentJobAccess Jobs(int? liveEpoch)
    {
        var jobs = Substitute.For<IAgentJobAccess>();
        jobs.FindByIdAsync(Arg.Any<JobHolder>(), Binding.RunId, Binding.JobId, Arg.Any<CancellationToken>())
            .Returns(new AgentJob(Binding.JobId, Binding.ProjectId, "shard-1", [Binding.Epoch], liveEpoch));
        return jobs;
    }

    private static ValueTask<Result<Evidgate.Modules.Authoring.Contracts.ApprovedScriptRevisionDto>> RevisionAsync(
        GetApprovedScriptRevisionQuery query, IAgentJobAccess jobs, ITenantDb db)
    {
        var principals = Substitute.For<IRequestPrincipalAccessor>();
        principals.Current.Returns(RequestPrincipal.ForHostedJob(Worker, Binding, [Permissions.Authoring.Read]));
        var handler = new GetApprovedScriptRevisionQueryHandler(
            db, Scopes(), principals, Substitute.For<IRequestTenantContextAccessor>(), jobs);
        return handler.Handle(query, TestContext.Current.CancellationToken);
    }
}
