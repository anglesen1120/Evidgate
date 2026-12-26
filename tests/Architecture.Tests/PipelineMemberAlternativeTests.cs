using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Behaviours;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Mediator;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Architecture.Tests;

/// <summary>
/// <c>MemberAlternative</c> is the one place a handler admits a second permission: a member holding either runs it,
/// one holding neither is refused, and a credential that is not a member is never asked for the alternative.
/// </summary>
public sealed class PipelineMemberAlternativeTests
{
    private const string Primary = "sample:read";
    private const string Alternative = "sample:write";

    [Theory]
    [InlineData(Primary, true)]
    [InlineData(Alternative, true)]
    [InlineData("sample:other", false)]
    public async Task A_Member_Runs_The_Handler_With_Either_Permission_And_Not_Without_Both(string held, bool runs)
    {
        var (result, _) = await DispatchAsync(RequestPrincipal.Member(Guid.CreateVersion7()), held);

        result.IsSuccess.ShouldBe(runs);
        if (!runs)
        {
            ResultFactory.TryGetFailure(result, out var error).ShouldBeTrue();
            error!.Status.ShouldBe(403);
        }
    }

    [Fact]
    public async Task A_Credential_That_Is_Not_A_Member_Is_Never_Asked_For_The_Alternative()
    {
        var token = RequestPrincipal.ApiToken(Guid.CreateVersion7(), Guid.CreateVersion7(), [Alternative]);

        var (result, asked) = await DispatchAsync(token, Alternative);

        result.IsSuccess.ShouldBeFalse();
        asked.ShouldBe([Primary]);
    }

    private static async Task<(Result<Guid> Result, List<string> Asked)> DispatchAsync(
        IRequestPrincipal principal,
        string held)
    {
        var evaluator = new HeldPermission(held);

        var tenant = Substitute.For<IRequestTenantContextAccessor>();
        tenant.Require().Returns(new RequestTenantContext(Guid.CreateVersion7(), ProjectId: null));
        var principals = Substitute.For<IRequestPrincipalAccessor>();
        principals.Current.Returns(principal);
        using var services = new ServiceCollection()
            .AddSingleton<ICommandHandler<EitherCommand, Result<Guid>>>(new EitherHandler())
            .BuildServiceProvider();

        var behaviour = new AuthorizationBehaviour<EitherCommand, Result<Guid>>(
            services, evaluator, tenant, principals, Substitute.For<IAuditTrail>());
        var result = await behaviour.Handle(
            new EitherCommand(),
            (_, _) => ValueTask.FromResult(Result.Success(Guid.CreateVersion7())),
            TestContext.Current.CancellationToken);

        return (result, evaluator.Asked);
    }

    /// <summary>Grants exactly one permission and records what it was asked.</summary>
    private sealed class HeldPermission(string held) : IPermissionEvaluator
    {
        public List<string> Asked { get; } = [];

        public ValueTask<PermissionDecision> EvaluateAsync(
            string permission,
            IRequestPrincipal principal,
            IRequestTenantContext context,
            CancellationToken cancellationToken)
        {
            Asked.Add(permission);
            return ValueTask.FromResult(permission == held
                ? PermissionDecision.Granted
                : PermissionDecision.Denied(ApiErrorCode.Forbidden));
        }
    }

    private sealed record EitherCommand : ICommand<Result<Guid>>;

    [Permission(Primary, MemberAlternative = Alternative)]
    private sealed class EitherHandler : ICommandHandler<EitherCommand, Result<Guid>>
    {
        public ValueTask<Result<Guid>> Handle(EitherCommand command, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Result.Success(Guid.CreateVersion7()));
    }
}
