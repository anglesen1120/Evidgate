using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace Contract.Tests;

/// <summary>
/// The tenant decisions bind no body so only the authenticated principal can approve or revoke. Pinning their
/// statuses beside the list shape keeps the documentation clients consume aligned with the served routes.
/// </summary>
public sealed class SupportGrantContractTests
{
    private const string RequestPath = "/support-grants";
    private const string RequestOperationId = "requestSupportGrant";
    private const string ApprovePath = "/support-grants/{g}/approve";
    private const string RevokePath = "/support-grants/{g}/revoke";
    private const string ListPath = "/orgs/{o}/support-grants";

    /// <summary>The twelve fields the list view carries: the request, the derived state and the decision.</summary>
    private static readonly string[] ViewFields =
    [
        "id", "org_id", "operator_user_id", "scopes", "project_ids", "reason",
        "state", "approved_by", "approved_at", "expires_at", "revoked_at", "created_at",
    ];

    [Fact]
    public void Spec_Declares_TheThreeTenantSupportOperations()
    {
        var spec = OpenApiSpec.Load();

        spec.PathKeys.ShouldNotContain(RequestPath);
        spec.PathKeys.ShouldContain(ApprovePath);
        spec.PathKeys.ShouldContain(RevokePath);
        spec.PathKeys.ShouldContain(ListPath);
        spec.SchemaNames.ShouldContain("SupportGrant");
        spec.SchemaNames.ShouldContain("SupportGrantList");
    }

    /// <summary>
    /// The tenant's two decisions: no body at all (so nothing in the request can name an approver), the approver's
    /// permission, the key the replay store claims, and a 200 with no content. The refusal vocabulary a client reads
    /// is pinned beside them; the module suite proves the handlers produce it.
    /// </summary>
    [Fact]
    public void Decisions_AreBodilessIdempotentAndPrincipalOnly()
    {
        var spec = OpenApiSpec.Load();

        foreach (var path in new[] { ApprovePath, RevokePath })
        {
            var operation = spec.Operation(path, "post");
            operation["x-permission"]!.GetValue<string>().ShouldBe("support:approve");
            operation.ShouldNotContain(
                pair => pair.Key == "requestBody",
                $"{path} documents no body: the approver is the authenticated principal");
            spec.ParameterRefs(path, "post").ShouldContain("IdempotencyKey");
            spec.ParameterRefs(path, "post").ShouldContain("SupportGrantId");

            var responses = operation["responses"]!.AsObject();
            responses.ContainsKey("200").ShouldBeTrue();
            responses.ShouldNotContain(pair => pair.Key == "201" || pair.Key == "204");
            responses["200"]!.AsObject().ShouldNotContain(
                pair => pair.Key == "content",
                $"{path} answers 200 with no body");
            responses.ContainsKey("400").ShouldBeTrue();
            responses.ContainsKey("409").ShouldBeTrue();
            responses.ContainsKey("412").ShouldBeTrue();
            responses.ContainsKey("422").ShouldBe(
                path == ApprovePath, "only approval has the two-person rule; revoke has no 422");
        }

        spec.DocumentedText("approveSupportGrant").ShouldContain("403 `approver_not_tenant_admin`", Case.Sensitive);
        spec.DocumentedText("approveSupportGrant").ShouldContain("422 `approver_must_differ`", Case.Sensitive);
        spec.DocumentedText("approveSupportGrant").ShouldContain("409 `grant_not_requested`", Case.Sensitive);
        spec.DocumentedText("revokeSupportGrant").ShouldContain("409 `grant_already_revoked`", Case.Sensitive);
    }

    /// <summary>
    /// The operator's request is served on the operator origin (<c>POST /internal/operator/support-grants</c>), which
    /// the contract excludes, so no tenant path or operation id may claim it.
    /// </summary>
    [Fact]
    public void Request_IsNotATenantContractOperation()
    {
        var spec = OpenApiSpec.Load();

        spec.PathKeys.ShouldNotContain(RequestPath);
        spec.PathKeys.ShouldNotContain(RequestPath + "/mine");
        spec.PathKeys.ShouldNotContain(path => path.StartsWith("/internal/", StringComparison.Ordinal));
        Should.Throw<KeyNotFoundException>(() => spec.DocumentedText(RequestOperationId));
    }

    [Fact]
    public void List_DeclaresTheKeysetPageAndItsDerivedState()
    {
        var spec = OpenApiSpec.Load();
        var operation = spec.Operation(ListPath, "get");

        operation["x-permission"]!.GetValue<string>().ShouldBe("support:read");
        spec.ParameterRefs(ListPath, "get").ShouldContain("OrgId");
        spec.ParameterRefs(ListPath, "get").ShouldContain("Cursor");
        spec.ParameterRefs(ListPath, "get").ShouldContain("Limit");
        spec.ResponseKeys(ListPath, "get").ShouldContain("200");
        operation["responses"]!["200"]!["content"]!["application/json"]!["schema"]!["$ref"]!
            .GetValue<string>()
            .ShouldBe("#/components/schemas/SupportGrantList");

        var list = spec.Schema("SupportGrantList");
        list["required"]!.AsArray().Select(entry => entry!.GetValue<string>()).ShouldBe(["items", "next_cursor"]);
        list["properties"]!["items"]!["items"]!["$ref"]!.GetValue<string>()
            .ShouldBe("#/components/schemas/SupportGrant");

        var view = spec.Schema("SupportGrant")["properties"]!.AsObject();
        view.Select(pair => pair.Key).Order(StringComparer.Ordinal).ShouldBe(ViewFields.Order(StringComparer.Ordinal));
        view["state"]!["enum"]!.AsArray().Select(entry => entry!.GetValue<string>())
            .ShouldBe(["requested", "approved", "revoked", "expired"], "expiry is derived, so it is a state a client reads");
        foreach (var decision in new[] { "approved_by", "approved_at", "revoked_at" })
        {
            view[decision]!["type"]!.AsArray().Select(entry => entry!.GetValue<string>())
                .ShouldContain("null", $"'{decision}' is absent while the grant is requested");
        }
    }
}
