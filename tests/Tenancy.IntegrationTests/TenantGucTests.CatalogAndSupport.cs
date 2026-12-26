namespace Tenancy.IntegrationTests;

public sealed partial class TenantGucTests
{
    private static async Task SeedDraftAsync(TenantScope scope, Guid orgId, Guid projectId, Guid authorMembershipId)
    {
        await scope.ExecuteAsync(
            """
            insert into public.draft
                (id, org_id, project_id, author_membership_id, kind, base_commit, content)
            values (@id, @org_id, @project_id, @author_membership_id, 'template', 'abcdef0', '{}'::jsonb)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("author_membership_id", authorMembershipId));
    }

    private async Task SeedSupportGrantAsync(
        string database, TenantScope scope, Guid orgId, Guid projectId, Guid operatorUserId)
    {
        var operatorId = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(
            database,
            $"""
            insert into public.platform_operator (id, issuer, subject)
            values ('{operatorId}', 'https://accounts.google.com', 'op-{operatorId:N}');
            """);
        var grantId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.support_grant
                (id, org_id, operator_user_id, scopes, project_ids, reason, expires_at)
            values (@id, @org_id, @operator_user_id, array['case:read'], array[@project_id]::uuid[],
                    'Tenant visibility positive control', now() + interval '1 hour')
            """,
            ("id", grantId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("operator_user_id", operatorId));
        await SeedPlanAssignmentAsync(scope, orgId, grantId, operatorId);
        await SeedSignUpRowsAsync(scope, orgId);
    }

    private static async Task SeedSignUpRowsAsync(TenantScope scope, Guid orgId)
    {
        var userId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            "insert into public.\"user\" (id, email) values (@id, @email)",
            ("id", userId),
            ("email", $"self-{userId:N}@example.test"));
        await scope.ExecuteAsync(
            "insert into public.self_signup (id, org_id, user_id) values (@id, @org_id, @user_id)",
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("user_id", userId));
        await scope.ExecuteAsync(
            """
            insert into public.legal_acceptance (id, org_id, user_id, document, version, sha256, language)
            values (@id, @org_id, @user_id, 'terms', '1', repeat('a', 64), 'vi')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("user_id", userId));
    }

    private static async Task SeedPlanAssignmentAsync(TenantScope scope, Guid orgId, Guid grantId, Guid operatorId)
    {
        var revisionId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.usage_plan_revision
                (id, code, seq, label, results_limit, ai_credit_limit_micro, actor_id)
            values (@id, @code, 1, 'Positive control', 5, 0, @actor)
            """,
            ("id", revisionId),
            ("code", "p" + revisionId.ToString("N")),
            ("actor", operatorId));
        await scope.ExecuteAsync(
            """
            insert into public.usage_plan_assignment
                (id, org_id, seq, plan_revision_id, results_limit, ai_credit_limit_micro, grant_id, operator_id,
                 request_key, request_hash)
            values (@id, @org_id, 1, @revision, 5, 0, @grant, @operator, @key, @hash)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("revision", revisionId),
            ("grant", grantId),
            ("operator", operatorId),
            ("key", "positive-control-" + revisionId.ToString("N")),
            ("hash", new byte[32]));
    }
}
