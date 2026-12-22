using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Util;

namespace Evidgate.Modules.Authoring.Application.Intake;

/// <summary>
/// Wraps PdfPig's default filter provider so every decode at every chain position charges the document's decode budget.
/// Flate bodies are counted before PdfPig inflates them; LZW and RunLength decoders are refused fail-closed.
/// </summary>
internal sealed class PdfFilterProvider : IFilterProvider
{
    private readonly PdfDecodeBudget budget;

    public PdfFilterProvider(PdfDecodeBudget budget)
    {
        this.budget = budget;
    }

    public IReadOnlyList<IFilter> GetFilters(DictionaryToken dictionary) =>
        Wrap(DefaultFilterProvider.Instance.GetFilters(dictionary));

    public IReadOnlyList<IFilter> GetNamedFilters(IReadOnlyList<NameToken> names) =>
        Wrap(DefaultFilterProvider.Instance.GetNamedFilters(names));

    public IReadOnlyList<IFilter> GetAllFilters() =>
        Wrap(DefaultFilterProvider.Instance.GetAllFilters());

    private IFilter[] Wrap(IReadOnlyList<IFilter> filters)
    {
        if (filters.Count == 0)
        {
            return Array.Empty<IFilter>();
        }

        var wrapped = new IFilter[filters.Count];

        for (var index = 0; index < filters.Count; index++)
        {
            wrapped[index] = new BudgetedFilter(filters[index], budget);
        }

        return wrapped;
    }

    private sealed class BudgetedFilter(IFilter inner, PdfDecodeBudget budget) : IFilter
    {
        public bool IsSupported => inner.IsSupported;

        public Memory<byte> Decode(Memory<byte> input, DictionaryToken streamDictionary, IFilterProvider filterProvider, int filterIndex)
        {
            budget.ThrowIfExceeded();
            budget.CheckDeadline();

            if (inner is LzwFilter or RunLengthFilter)
            {
                budget.Refuse();
                budget.ThrowIfExceeded();
            }

            if (inner is FlateFilter)
            {
                return DecodeFlate(input, streamDictionary, filterProvider, filterIndex);
            }

            if (inner is CcittFaxDecodeFilter)
            {
                RefuseOversizedCcitt(streamDictionary, filterIndex);
            }

            var output = inner.Decode(input, streamDictionary, filterProvider, filterIndex);
            budget.Charge(output.Length);
            budget.ThrowIfExceeded();
            return output;
        }

        private Memory<byte> DecodeFlate(Memory<byte> input, DictionaryToken streamDictionary, IFilterProvider filterProvider, int filterIndex)
        {
            ChargePredictorBuffers(streamDictionary, filterIndex);

            var (emitted, complete) = PdfFlateScan.Inflate(input, budget);
            budget.ThrowIfExceeded();

            var output = inner.Decode(input, streamDictionary, filterProvider, filterIndex);

            if (complete)
            {
                if (output.Length > emitted)
                {
                    budget.Charge(output.Length - emitted);
                }
            }
            else
            {
                budget.Charge(output.Length);
            }

            budget.ThrowIfExceeded();
            return output;
        }

        private void ChargePredictorBuffers(DictionaryToken streamDictionary, int filterIndex)
        {
            var parameters = DecodeParameterResolver.GetFilterParameters(streamDictionary, filterIndex);

            if (parameters.GetIntOrDefault(NameToken.Predictor, -1) <= 1)
            {
                return;
            }

            var colors = Math.Min(parameters.GetIntOrDefault(NameToken.Colors, 1), 32);
            var bits = parameters.GetIntOrDefault(NameToken.BitsPerComponent, 8);
            var columns = parameters.GetIntOrDefault(NameToken.Columns, 1);

            if (colors <= 0 || bits <= 0 || columns <= 0)
            {
                return;
            }

            long row;
            try
            {
                row = checked(((long)colors * bits * columns + 7) / 8);
                row = checked(row * 2);
            }
            catch (OverflowException)
            {
                budget.Refuse();
                budget.ThrowIfExceeded();
                return;
            }

            budget.Charge(row);
            budget.ThrowIfExceeded();
        }

        private void RefuseOversizedCcitt(DictionaryToken streamDictionary, int filterIndex)
        {
            var parameters = DecodeParameterResolver.GetFilterParameters(streamDictionary, filterIndex);
            var columns = parameters.GetIntOrDefault(NameToken.Columns, 1728);
            var rows = parameters.GetIntOrDefault(NameToken.Rows);
            var height = streamDictionary.GetIntOrDefault(NameToken.Height, NameToken.H);
            rows = rows <= 0 || height <= 0 ? Math.Max(rows, height) : height;

            if (columns <= 0 || rows <= 0)
            {
                return;
            }

            long size;
            try
            {
                size = checked((((long)columns + 7) / 8) * rows);
            }
            catch (OverflowException)
            {
                budget.Refuse();
                budget.ThrowIfExceeded();
                return;
            }

            if (size > budget.Remaining)
            {
                budget.Refuse();
            }

            budget.ThrowIfExceeded();
        }
    }
}
