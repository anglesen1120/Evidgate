using System.Text;

namespace Evidgate.Modules.Healing.Domain;

/// <summary>The kinds of AI credit entry; <see cref="CreditMath.Wire"/> maps each to its column value.</summary>
internal enum CreditEntryKind
{
    /// <summary>Credit added to the available balance.</summary>
    Grant,

    /// <summary>Credit held for a call in flight: available moves to reserved.</summary>
    Reserve,

    /// <summary>A call's actual cost: the credit leaves the reserved part for good.</summary>
    Consume,

    /// <summary>A reserve given back: reserved moves to available.</summary>
    Refund,

    /// <summary>A grant that lapsed: credit leaves the available balance.</summary>
    Expire,

    /// <summary>An operator correction: the one signed kind.</summary>
    Adjust,
}

/// <summary>An account's two parts, both in micro-units and never negative.</summary>
/// <param name="AvailableMicro">What a new reserve may draw on.</param>
/// <param name="ReservedMicro">What calls in flight hold.</param>
internal readonly record struct CreditBalance(long AvailableMicro, long ReservedMicro);

/// <summary>
/// The one definition of what an entry does to an account (integer micro-units, no floating point). The writer applies
/// the same function to the stored account, and the tests fold an entry list through it, so the log and the balance
/// cannot disagree about a kind.
/// </summary>
internal static class CreditMath
{
    /// <summary>The longest <c>reason</c> an entry holds, in UTF-16 units (the column bound).</summary>
    internal const int MaxReasonLength = 500;

    /// <summary>The longest caller key of a call-less entry, which keeps the whole billing key inside 200 characters.</summary>
    internal const int MaxIdempotencyKeyLength = 150;

    /// <summary>The column value of <paramref name="kind"/>.</summary>
    /// <param name="kind">A declared kind.</param>
    internal static string Wire(CreditEntryKind kind) => kind switch
    {
        CreditEntryKind.Grant => "grant",
        CreditEntryKind.Reserve => "reserve",
        CreditEntryKind.Consume => "consume",
        CreditEntryKind.Refund => "refund",
        CreditEntryKind.Expire => "expire",
        CreditEntryKind.Adjust => "adjust",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "not a credit entry kind"),
    };

    /// <summary>True for the kinds that belong to one call (<c>call_id</c> set).</summary>
    /// <param name="kind">A declared kind.</param>
    internal static bool IsCallBound(CreditEntryKind kind) =>
        kind is CreditEntryKind.Reserve or CreditEntryKind.Consume or CreditEntryKind.Refund;

    /// <summary>True when <paramref name="amountMicro"/> is a legal amount for <paramref name="kind"/>.</summary>
    /// <param name="kind">A declared kind.</param>
    /// <param name="amountMicro">The amount: positive, except an adjustment, which is non-zero.</param>
    internal static bool IsValidAmount(CreditEntryKind kind, long amountMicro) =>
        kind == CreditEntryKind.Adjust ? amountMicro != 0 && amountMicro != long.MinValue : amountMicro > 0;

    /// <summary>
    /// Applies one entry to <paramref name="balance"/>. It refuses (false) an amount illegal for the kind, an overflow of
    /// either part, and any result that would leave a part below zero, so a refused entry changes nothing.
    /// </summary>
    /// <param name="balance">The account before the entry.</param>
    /// <param name="kind">The entry kind.</param>
    /// <param name="amountMicro">The entry amount.</param>
    /// <param name="next">The account after the entry when it is applied.</param>
    /// <param name="releasedMicro">For a settlement, the reserve it releases (defaults to the amount).</param>
    internal static bool TryApply(
        CreditBalance balance,
        CreditEntryKind kind,
        long amountMicro,
        out CreditBalance next,
        long? releasedMicro = null)
    {
        next = balance;

        if (!IsValidAmount(kind, amountMicro) || balance.AvailableMicro < 0 || balance.ReservedMicro < 0)
        {
            return false;
        }

        if (kind == CreditEntryKind.Consume && (releasedMicro ?? amountMicro) < amountMicro)
        {
            return false;
        }

        if (kind == CreditEntryKind.Refund && releasedMicro is { } refunded && refunded != amountMicro)
        {
            return false;
        }

        var (available, reserved) = Deltas(kind, amountMicro, releasedMicro);
        var availableAfter = balance.AvailableMicro + available;
        var reservedAfter = balance.ReservedMicro + reserved;

        if (availableAfter < 0 || reservedAfter < 0 || availableAfter > long.MaxValue || reservedAfter > long.MaxValue)
        {
            return false;
        }

        next = new CreditBalance((long)availableAfter, (long)reservedAfter);
        return true;
    }

    /// <summary>The effect of one valid entry on each part, widened to <see cref="decimal"/> so no sum can wrap.</summary>
    /// <param name="kind">The entry kind.</param>
    /// <param name="amountMicro">The entry amount.</param>
    internal static (decimal Available, decimal Reserved) Deltas(CreditEntryKind kind, long amountMicro, long? releasedMicro = null)
    {
        decimal amount = amountMicro;
        decimal released = releasedMicro ?? amountMicro;

        return kind switch
        {
            CreditEntryKind.Grant => (amount, 0m),
            CreditEntryKind.Reserve => (-amount, amount),
            // A settlement releases the whole hold; a consume returns the unused part to available.
            CreditEntryKind.Consume => (released - amount, -released),
            CreditEntryKind.Refund => (amount, -released),
            CreditEntryKind.Expire => (-amount, 0m),
            CreditEntryKind.Adjust => (amount, 0m),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "not a credit entry kind"),
        };
    }

    /// <summary>
    /// Converts a provider cost to micro-credit: rounded up, zero for a non-positive cost, clamped to the largest
    /// storable amount. Ceiling keeps a fraction of a micro-unit from being lost to rounding.
    /// </summary>
    /// <param name="cost">The cost in credit units.</param>
    internal static long ToMicro(decimal cost)
    {
        if (cost <= 0m)
        {
            return 0;
        }

        if (cost >= long.MaxValue / 1_000_000m)
        {
            return long.MaxValue;
        }

        return (long)decimal.Ceiling(cost * 1_000_000m);
    }

    /// <summary>
    /// True when <paramref name="value"/> holds no NUL and no unpaired surrogate, which PostgreSQL <c>text</c> cannot store.
    /// </summary>
    /// <param name="value">The candidate text.</param>
    internal static bool IsStorable(string value)
    {
        for (var index = 0; index < value.Length; index++)
        {
            if (value[index] == '\0' || !Rune.TryGetRuneAt(value, index, out var rune))
            {
                return false;
            }

            if (!rune.IsBmp)
            {
                index++;
            }
        }

        return true;
    }

    /// <summary>The length the column checks count: Unicode code points, not UTF-16 units. Call it on storable text.</summary>
    /// <param name="value">The candidate text.</param>
    internal static int CodePointLength(string value) => value.EnumerateRunes().Count();
}
