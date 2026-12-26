namespace Evidgate.Testing;

/// <summary>
/// Locates the built parse child for a test that starts a Worker or drives the runner. Shared source, linked into
/// each test project that needs it, beside <see cref="RepositoryPaths"/>.
/// </summary>
internal static class ParseChildAssembly
{
    /// <summary>
    /// <c>tests/&lt;project&gt;/bin/&lt;configuration&gt;/&lt;framework&gt;/</c> → the child's own
    /// <c>src/Evidgate.Parser/bin/&lt;configuration&gt;/&lt;framework&gt;/Evidgate.Parser.dll</c>. A project reference
    /// (direct, or through the Worker) builds it first; a test output holds no <c>parser/</c> directory of its own.
    /// </summary>
    /// <returns>The absolute assembly path, or throws when this build did not produce it.</returns>
    internal static string Locate()
    {
        var marker = string.Concat(Path.DirectorySeparatorChar, "bin", Path.DirectorySeparatorChar);
        var output = AppContext.BaseDirectory;
        var index = output.IndexOf(marker, StringComparison.Ordinal);
        if (index < 0)
        {
            throw new InvalidOperationException($"cannot derive the build configuration from '{output}' (no bin segment)");
        }

        var configuration = output[(index + marker.Length)..]
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar])[0];
        var framework = Path.GetFileName(Path.TrimEndingDirectorySeparator(output));
        var assembly = Path.Combine(RepositoryPaths.RepoRoot, "src", "Evidgate.Parser", "bin", configuration, framework,
            "Evidgate.Parser.dll");

        return File.Exists(assembly)
            ? assembly
            : throw new InvalidOperationException(
                $"{assembly} is missing: build the project so the parse child is built beside it");
    }
}
