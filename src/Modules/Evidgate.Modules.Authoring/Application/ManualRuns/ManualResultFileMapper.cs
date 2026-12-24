using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Evidence.Contracts;

namespace Evidgate.Modules.Authoring.Application.ManualRuns;

/// <summary>Maps the stored evidence files of a result to what a reader may see: no link and no object key.</summary>
internal static class ManualResultFileMapper
{
    /// <summary>The DTOs of one result's files, ordered by artifact id.</summary>
    /// <param name="files">The files linked to the result.</param>
    internal static IReadOnlyList<ManualResultFileDto> Dtos(IEnumerable<ManualEvidenceFile> files) =>
        [.. files
            .OrderBy(f => f.ArtifactId.ToString("D"), StringComparer.Ordinal)
            .Select(f => new ManualResultFileDto(
                f.ArtifactId,
                f.Kind,
                f.Bytes,
                f.State,
                f.ScanState,
                f.FileName))];

    /// <summary>Groups the files of a page of results by result, each group already in DTO form.</summary>
    /// <param name="filesByResult">The files of each result, keyed by result id.</param>
    internal static IReadOnlyDictionary<Guid, IReadOnlyList<ManualResultFileDto>> ByResult(
        IReadOnlyDictionary<Guid, List<ManualEvidenceFile>> filesByResult) =>
        filesByResult.ToDictionary(pair => pair.Key, pair => Dtos(pair.Value));
}
