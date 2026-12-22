using Npgsql;

namespace Isolation.Tests.Api;

internal static class RoleProfileReadSeed
{
    // A custom profile exists only after a create write, and this suite writes none (the profile writer is
    // Tenancy.IntegrationTests' subject), so the owner inserts the identity and its version 1 that the detail and
    // version-timeline probes of a foreign project must not reveal. The document is the smallest one the validator
    // accepts, so the caller's own reads are real positive controls.
    private const string Content =
        """{"name":"Isolation profile","description":"","language":"en","style_instructions":"","allowed_output_kinds":["checklist"]}""";

    // sha256: over the RFC 8785 canonical form of {"content": <document>, "retired": false}.
    private const string Hash =
        "sha256:d1ed40d171f9c50d567752f5407f5ee279c3812f24f912b55dd8469be400fc41";

    internal static async Task<Guid> SeedAsync(
        string connectionString, Guid org, Guid project, Guid authorMembership, CancellationToken token)
    {
        var profileId = Guid.CreateVersion7();
        var versionId = Guid.CreateVersion7();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(token);
        const string profileSql = """
            insert into public.role_profile (id, org_id, project_id)
            values (@id, @org, @project)
            """;
        await using (var profile = new NpgsqlCommand(profileSql, connection))
        {
            profile.Parameters.AddWithValue("id", profileId);
            profile.Parameters.AddWithValue("org", org);
            profile.Parameters.AddWithValue("project", project);
            await profile.ExecuteNonQueryAsync(token);
        }

        const string versionSql = """
            insert into public.role_profile_version
                (id, org_id, project_id, profile_id, version_no, content, retired, content_hash, author_membership_id)
            values (@id, @org, @project, @profile, 1, @content::jsonb, false, @hash, @membership)
            """;
        await using var version = new NpgsqlCommand(versionSql, connection);
        version.Parameters.AddWithValue("id", versionId);
        version.Parameters.AddWithValue("org", org);
        version.Parameters.AddWithValue("project", project);
        version.Parameters.AddWithValue("profile", profileId);
        version.Parameters.AddWithValue("content", Content);
        version.Parameters.AddWithValue("hash", Hash);
        version.Parameters.AddWithValue("membership", authorMembership);
        await version.ExecuteNonQueryAsync(token);
        return profileId;
    }
}
