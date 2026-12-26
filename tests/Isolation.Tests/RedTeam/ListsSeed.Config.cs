using Npgsql;

namespace Isolation.Tests.RedTeam;

public partial class RedTeamFixture
{
    private static async Task SeedListConfigAsync(NpgsqlConnection db, ListsSide side, CancellationToken cancellationToken)
    {
        await SeedListIntegrationsAsync(db, side, cancellationToken).ConfigureAwait(false);
        await SeedListPagedRowsAsync(db, side, cancellationToken).ConfigureAwait(false);
        await SeedListProjectRowsAsync(db, side, cancellationToken).ConfigureAwait(false);
    }

    private static async Task SeedListIntegrationsAsync(NpgsqlConnection db, ListsSide side, CancellationToken cancellationToken)
    {
        // The background parts seed a jira_cloud connection; one live connection per provider and project.
        await ExecuteAsync(
            db,
            """
            insert into public.tracker_connection (id, org_id, project_id, provider, state, access_token_cipher,
              token_expires_at, granted_scopes, created_by_membership_id)
            values (@connection, @org, @project, 'linear', 'active', 'synthetic-cipher',
              now() + interval '365 days', 'read', @member);
            insert into public.webhook_endpoint
                (id, org_id, project_id, url, secret_ciphertext, secret_hint, state, created_by)
            values (@endpoint, @org, @project, 'https://93.184.216.34/' || @tag, '\x01'::bytea, 'abcd', 'disabled', @member);
            insert into public.policy_revision
                (id, org_id, project_id, revision_no, hash, body, state, created_by)
            select @policy, @org, @project, coalesce(max(revision_no), 0) + 1, 'sha256:' || @key, '{}'::jsonb, 'draft', @member
              from public.policy_revision where org_id = @org and project_id = @project
            """,
            cancellationToken,
            ("connection", side.Id("connection")),
            ("endpoint", side.Id("endpoint")),
            ("policy", side.Id("policy")),
            ("org", side.Org.Id),
            ("project", side.Project.Id),
            ("member", side.Org.Admin.MembershipId),
            ("tag", side.Tag),
            ("key", side.ExecutionKey(3))).ConfigureAwait(false);
    }

    private static async Task SeedListPagedRowsAsync(NpgsqlConnection db, ListsSide side, CancellationToken cancellationToken)
    {
        for (var number = 1; number <= 2; number++)
        {
            await ExecuteAsync(
                db,
                """
                insert into public.hosted_egress_origin (id, org_id, project_id, host, port)
                values (@origin, @org, @project, @name || '.lists.example.test', 443);
                insert into public.deploy_target (id, org_id, project_id, name) values (@target, @org, @project, @name);
                insert into public.tracker_item
                    (id, org_id, project_id, connection_id, provider_id, provider_key, kind, url, content_hash, title, is_open)
                values (@item, @org, @project, @connection, @name, @name, 'bug', 'https://tracker.example.test/' || @name,
                    'sha256:' || @key, @name || ' bug', true);
                insert into public.tracker_item_link
                    (id, org_id, project_id, tracker_item_id, manual_test_case_id, linked_by_membership_id)
                values (@link, @org, @project, @item, @case, @member);
                insert into public.webhook_outbound_delivery
                    (id, org_id, project_id, endpoint_id, event_type, event_id, state, attempts)
                values (@delivery, @org, @project, @endpoint, 'evaluation.created', @evaluation, 'delivered', 1);
                insert into public.project_ai_settings
                    (id, org_id, project_id, version_no, languages, content_hash, author_membership_id, reason)
                values (@settings, @org, @project, @number, array['en'], 'sha256:' || @key, @member, @name || ' settings')
                """,
                cancellationToken,
                ("origin", side.Id($"origin-{number}")),
                ("target", side.Id($"target-{number}")),
                ("item", side.Id($"item-{number}")),
                ("link", side.Id($"link-{number}")),
                ("delivery", side.Id($"delivery-{number}")),
                ("settings", side.Id($"settings-{number}")),
                ("connection", side.Id("connection")),
                ("endpoint", side.Id("endpoint")),
                ("evaluation", side.Id($"evaluation-{number}")),
                ("case", side.Project.AuthoringManualCaseId),
                ("org", side.Org.Id),
                ("project", side.Project.Id),
                ("member", side.Org.Admin.MembershipId),
                ("name", $"{side.Tag}-{number}"),
                ("number", number),
                ("key", side.ExecutionKey(number))).ConfigureAwait(false);
        }
    }

    private static async Task SeedListProjectRowsAsync(NpgsqlConnection db, ListsSide side, CancellationToken cancellationToken)
    {
        await ExecuteAsync(
            db,
            """
            insert into public.security_event (id, org_id, project_id, type, severity, actor, details)
            values (@id, @org, @project, 'auth_failure', 'info', '{"kind":"system"}'::jsonb, '{"count":1}'::jsonb);
            insert into public.usage_rollup (id, org_id, project_id, period, metric, total_quantity, row_count, computed_at)
            values (@rollup, @org, @project, to_char(now() at time zone 'utc', 'YYYY-MM'), 'support_hours', 1, 1, now());
            insert into public.feature_node (id, org_id, project_id, kind, title, position)
            values (@node, @org, @project, 'module', @tag || '-module', 900)
            """,
            cancellationToken,
            ("id", side.Id("security-event")),
            ("node", side.Id("node")),
            ("tag", side.Tag),
            ("rollup", side.Id("rollup")),
            ("org", side.Org.Id),
            ("project", side.Project.Id)).ConfigureAwait(false);
    }

    // Rows that belong to an organization as a whole, plus the second rollup the victim's usage walk pages on.
    private static async Task SeedListOrgRowsAsync(NpgsqlConnection db, ListsSide side, CancellationToken cancellationToken)
    {
        await ExecuteAsync(
            db,
            """
            insert into public.agent_pool (id, org_id, pool_key, concurrency_cap, capability)
            values (@pool, @org, @tag || '-pool', 1, '{}'::jsonb);
            insert into public.template (id, org_id, kind, name, version, body_ref, conformance_rules)
            values (@template, @org, 'web', @tag || '-template', 1, 'sha256:' || @key, '[]'::jsonb)
            """,
            cancellationToken,
            ("pool", side.Id("pool")),
            ("template", side.Id("template")),
            ("org", side.Org.Id),
            ("tag", side.Tag),
            ("key", side.ExecutionKey(4))).ConfigureAwait(false);

        await ExecuteAsync(
            db,
            """
            insert into public.usage_rollup (id, org_id, project_id, period, metric, total_quantity, row_count, computed_at)
            values (@rollup, @org, @project, to_char(now() at time zone 'utc', 'YYYY-MM'), 'support_hours', 1, 1, now())
            on conflict do nothing
            """,
            cancellationToken,
            ("rollup", side.Id("rollup-other")),
            ("org", side.Org.Id),
            ("project", side.Org.Projects[1].Id)).ConfigureAwait(false);
    }
}
