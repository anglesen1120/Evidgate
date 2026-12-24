namespace Evidgate.Modules.Catalog.Domain;

/// <summary>
/// Framework and language of a pushed file, read from its path and text. The server decides, never the producer: the
/// two are part of the revision hash, so one rule must give one answer for one file.
/// </summary>
internal static class SourceKind
{
    /// <summary>Framework and language of <paramref name="path"/>; <c>unknown</c> and null for any other file kind.</summary>
    /// <param name="path">Repository path.</param>
    /// <param name="content">File text.</param>
    public static (string Framework, string? Language) Of(string path, string content)
    {
        var extension = System.IO.Path.GetExtension(path);

        return extension switch
        {
            ".ts" or ".tsx" or ".mts" or ".cts" => (ScriptFramework(content), "typescript"),
            ".js" or ".jsx" or ".mjs" or ".cjs" => (ScriptFramework(content), "javascript"),
            ".py" => (PythonFramework(content), "python"),
            _ => ("unknown", null),
        };
    }

    private static string ScriptFramework(string content)
    {
        if (Imports(content, "@playwright/test"))
        {
            return "playwright";
        }

        if (Imports(content, "vitest"))
        {
            return "vitest";
        }

        if (Imports(content, "@jest/globals"))
        {
            return "jest";
        }

        if (Has(content, "cy.visit(") || Has(content, "cy.get(") || Has(content, "cy.request("))
        {
            return "cypress";
        }

        return Imports(content, "mocha") ? "mocha" : "jest";
    }

    private static string PythonFramework(string content) =>
        (Has(content, "import unittest") || Has(content, "from unittest"))
        && !Has(content, "import pytest") && !Has(content, "from pytest")
            ? "unittest"
            : "pytest";

    // A quoted module name is how both `import … from` and `require` name a package.
    private static bool Imports(string content, string package) =>
        Has(content, "'" + package + "'") || Has(content, "\"" + package + "\"");

    private static bool Has(string content, string text) => content.Contains(text, StringComparison.Ordinal);
}
