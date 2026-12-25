using System.Text.Json;
using Shouldly;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>
/// The schema engine compiles its validators with Roslyn the first time a host validates a document, and that compile
/// resolves the reference assemblies listed in the host's <c>deps.json</c>. A build without the compile context carries
/// none of them, so the Api answers 500 on its first schema-validated request and a Worker task that reads a document
/// against a schema never completes. A test host supplies its own context, so only the host's built file shows it.
/// </summary>
public sealed class HostCompileContextTests
{
    [Theory]
    [InlineData("Evidgate.Api")]
    [InlineData("Evidgate.Worker")]
    public void Host_DepsJson_CarriesTheCompileContextTheSchemaCompileNeeds(string host)
    {
        var deps = HostLocator.AppHost(host) + ".deps.json";
        File.Exists(deps).ShouldBeTrue($"the {host} deps file is not next to the built host: {deps}");

        using var document = JsonDocument.Parse(File.ReadAllText(deps));
        var target = document.RootElement.GetProperty("targets").EnumerateObject().Single().Value;

        // The runtime pack's reference assemblies are the compile assets Roslyn resolves System.* from; without
        // PreserveCompilationContext no library in the file has a compile section at all.
        var runtime = target.EnumerateObject()
            .Where(library => library.Name.StartsWith("System.Runtime/", StringComparison.Ordinal))
            .Select(library => library.Value)
            .FirstOrDefault(value => value.TryGetProperty("compile", out _));

        runtime.ValueKind.ShouldBe(JsonValueKind.Object, $"the {host} deps file lists no compile assets; set PreserveCompilationContext on src/{host}");
        runtime.TryGetProperty("compile", out var compile).ShouldBeTrue();
        compile.TryGetProperty("System.Runtime.dll", out _).ShouldBeTrue(
            $"the runtime reference assemblies are missing from the {host} deps file, so a runtime validator compile cannot resolve System.*");
    }
}
