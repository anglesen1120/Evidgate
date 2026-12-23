using System.Globalization;

namespace Isolation.Tests;

/// <summary>
/// <c>requirement_link_review</c> names two distinct versions of one requirement (CHECK pinned &lt;&gt; reviewed),
/// while the factory caches one row per parent table and org: the second version is minted beside the first.
/// </summary>
internal sealed partial class TenantRowFactory
{
    // The parent version is cached per org, so each sibling of it needs its own number.
    private int _siblingVersions;

    private async Task<object> SiblingVersionAsync(GeneratedRow version)
    {
        var values = new Dictionary<string, object>(version.Values, StringComparer.Ordinal)
        {
            ["id"] = Guid.CreateVersion7(),
            ["version_no"] = Convert.ToInt32(version.Values["version_no"], CultureInfo.InvariantCulture) + ++_siblingVersions,
        };
        var sibling = GeneratedRow.Build(_schema, "public.requirement_version", values);
        await _insert(sibling.InsertSql, sibling.Parameters);
        return sibling.Values["id"];
    }

    /// <summary>Which of a review's two version keys still needs its own version row; the key under test is left alone.</summary>
    private sealed class ReviewVersions(string table, string? corruptedForeignKey)
    {
        public GeneratedRow? Parent { get; private set; }

        public string? SecondColumn { get; private set; }

        public bool Defers(string foreignKey)
        {
            // A pinned manual run case mints its version after the corrupt-row assignment
            // (TenantRowFactory.ManualRuns.cs), so the generic version key must not run first.
            if (string.Equals(table, "public.manual_run_case", StringComparison.Ordinal)
                && string.Equals(foreignKey, "manual_run_case_version_fk", StringComparison.Ordinal))
            {
                return true;
            }

            var column = Column(foreignKey);
            if (column is null || Parent is null || string.Equals(corruptedForeignKey, foreignKey, StringComparison.Ordinal))
            {
                return false;
            }

            SecondColumn = column;
            return true;
        }

        public void Saw(string foreignKey, GeneratedRow parent)
        {
            if (Column(foreignKey) is not null)
            {
                Parent = parent;
            }
        }

        private string? Column(string foreignKey) =>
            string.Equals(table, "public.requirement_link_review", StringComparison.Ordinal)
                ? foreignKey switch
                {
                    "requirement_link_review_pinned_version_fk" => "pinned_version_id",
                    "requirement_link_review_reviewed_version_fk" => "reviewed_version_id",
                    _ => null,
                }
                : null;
    }
}
