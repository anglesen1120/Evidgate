namespace Evidgate.Modules.Authoring.Application.Intake;

/// <summary>
/// One per-document budget for bytes emitted or buffered by every PDF stream decode, shared by all filter positions
/// and streams. The flag outlives an exception PdfPig swallows so the caller can still refuse after parsing.
/// </summary>
internal sealed class PdfDecodeBudget
{
    internal const long MaxDecodedBytes = 64L * 1024 * 1024;

    private long used;

    public PdfDecodeBudget(ExtractionDeadline deadline)
    {
        Deadline = deadline;
    }

    internal ExtractionDeadline Deadline { get; }

    internal bool Exceeded { get; private set; }

    internal long Remaining => Exceeded ? 0 : MaxDecodedBytes - used;

    internal void Charge(long bytes)
    {
        if (Exceeded || bytes <= 0)
        {
            return;
        }

        if (bytes > MaxDecodedBytes - used)
        {
            Exceeded = true;
            return;
        }

        used += bytes;
    }

    internal void Refuse() => Exceeded = true;

    internal void CheckDeadline() => Deadline.ThrowIfExpired();

    internal void ThrowIfExceeded()
    {
        if (Exceeded)
        {
            throw new ExtractionRefusedException(IntakeFailureCode.ArchiveLimitExceeded);
        }
    }
}
