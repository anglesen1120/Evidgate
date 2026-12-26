namespace Evidgate.Modules.Orchestrator.Contracts;

/// <summary>One run as one decision used it.</summary>
/// <param name="RunId">The run the decision names.</param>
/// <param name="ComponentKey">The release component the run answers for; null outside a release.</param>
/// <param name="EvidenceRevision">The frozen revision the decision judged; null when it judged none.</param>
public sealed record EvidenceUse(Guid RunId, string? ComponentKey, int? EvidenceRevision);

/// <summary>The stored facts about the evidence behind one <see cref="EvidenceUse"/>, on the database clock.</summary>
public sealed class EvidenceFacts
{
    /// <summary>The run of the use.</summary>
    public Guid RunId { get; set; }

    /// <summary>The component of the use; null outside a release.</summary>
    public string? ComponentKey { get; set; }

    /// <summary>The run is canceled.</summary>
    public bool RunCanceled { get; set; }

    /// <summary>The highest frozen revision of the run; null while nothing is frozen.</summary>
    public int? NewestRevision { get; set; }

    /// <summary>When the used revision was frozen; null when the use names none.</summary>
    public DateTimeOffset? EvidenceAt { get; set; }

    /// <summary>When the run first froze evidence, which is when it ended; null while nothing is frozen.</summary>
    public DateTimeOffset? RunEndedAt { get; set; }

    /// <summary>When the release recorded the component and its build digest; null outside a release.</summary>
    public DateTimeOffset? DigestRecordedAt { get; set; }

    /// <summary>The end of the window in which late results are still accepted; null when no window is open.</summary>
    public DateTimeOffset? LateUntil { get; set; }
}

/// <summary>
/// The read behind every "is this evidence out of date" fact. It runs inside the caller's tenant transaction, writes
/// nothing and judges nothing.
/// </summary>
public interface IEvidenceFreshnessReader
{
    /// <summary>The facts of every use in one statement; a use whose run is not visible yields none.</summary>
    /// <param name="releaseId">The release whose components the uses name; null outside a release.</param>
    /// <param name="uses">The runs as the decision used them.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    ValueTask<IReadOnlyList<EvidenceFacts>> ReadAsync(
        Guid? releaseId,
        IReadOnlyList<EvidenceUse> uses,
        CancellationToken cancellationToken);
}
