namespace Evidgate.Modules.Usage.Contracts;

/// <summary>Gives an organization the AI credit its plan revision carries. The owner of the credit account implements it.</summary>
public interface IPlanAiCreditGrant
{
    /// <summary>
    /// Appends the grant of a sign-up on the open tenant transaction of <paramref name="organizationId"/>. The commit is
    /// the caller's; a refused grant throws, so nothing of the sign-up stays.
    /// </summary>
    Task GrantAtSignUpAsync(Guid organizationId, long amountMicro, CancellationToken cancellationToken);
}
