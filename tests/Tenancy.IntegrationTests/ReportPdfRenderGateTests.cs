using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The PDF render gate is one process-wide semaphore, so every class whose tests take it renders through one
/// collection: xunit never runs two of them at once, and a held gate in one test cannot refuse another's PDF.
/// </summary>
[CollectionDefinition(Name)]
public sealed class ReportPdfRenderGateTests
{
    /// <summary>The collection name the gate-using classes join.</summary>
    public const string Name = "pdf render gate";
}
