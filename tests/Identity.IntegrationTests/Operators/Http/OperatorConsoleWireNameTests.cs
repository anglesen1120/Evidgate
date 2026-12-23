using System.Net;
using System.Text.Json;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// The console reads the operator routes without the OpenAPI document, so the synthetic bodies under
/// <c>fixtures/operator-console/</c> are the shared record of their member names: the real host's answers must
/// have exactly the fixture's recursive member names, and <c>operator-wire.spec.ts</c> reads the same files.
/// </summary>
[Trait("Category", "Docker")]
public sealed class OperatorConsoleWireNameTests(DatabaseFixture fixture)
{
    private const string FixtureGroup = PlatformSettingsGroups.Default;
    private const string FixtureSecretSlot = PlatformSettingsGroups.SecretSlot;

    [Fact]
    public async Task Session_settings_view_and_history_have_the_fixture_member_names()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost();
        var actor = await world.SignInOperatorAsync(host);

        var baseline = await SettingsApi.ViewAsync(actor, FixtureGroup);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var publish = await SettingsApi.PublishAsync(
            actor,
            baseline.ETag,
            SettingsApi.PublishJson(
                SettingsApi.FieldsJson(40, "beta"),
                new Dictionary<string, string>(StringComparer.Ordinal) { [FixtureSecretSlot] = "synthetic-secret" }),
            FixtureGroup);
        publish.Status.ShouldBe(HttpStatusCode.OK);

        var view = await SettingsApi.ViewAsync(actor, FixtureGroup);
        view.Status.ShouldBe(HttpStatusCode.OK);
        var history = await SettingsApi.HistoryAsync(actor, FixtureGroup);
        history.Status.ShouldBe(HttpStatusCode.OK);
        history.Json.GetProperty("items").GetArrayLength().ShouldBe(2);
        var session = await SettingsApi.SendOperatorAsync(actor, HttpMethod.Get, "/internal/operator/session");
        session.Status.ShouldBe(HttpStatusCode.OK);

        CompareWithFixture(session.Json, "session.json");
        CompareWithFixture(view.Json, "settings.json");
        CompareWithFixture(history.Json, "settings-history.json");
    }

    private static void CompareWithFixture(JsonElement actual, string fixtureName)
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(PermissionCatalogueFile.RepoRoot(), "fixtures", "operator-console", fixtureName)));
        CompareMemberNames(document.RootElement, actual, fixtureName + "$");
    }

    private static void CompareMemberNames(JsonElement fixture, JsonElement actual, string path)
    {
        if (fixture.ValueKind == JsonValueKind.Object)
        {
            actual.ValueKind.ShouldBe(JsonValueKind.Object, $"{path}: expected an object");
            var expected = fixture.EnumerateObject().Select(member => member.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            var found = actual.EnumerateObject().Select(member => member.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            found.ShouldBe(expected, $"{path}: member names differ");
            foreach (var member in fixture.EnumerateObject())
            {
                CompareMemberNames(member.Value, actual.GetProperty(member.Name), $"{path}.{member.Name}");
            }

            return;
        }

        if (fixture.ValueKind == JsonValueKind.Array)
        {
            actual.ValueKind.ShouldBe(JsonValueKind.Array, $"{path}: expected an array");
            var expectedItems = fixture.EnumerateArray().ToArray();
            var actualItems = actual.EnumerateArray().ToArray();
            actualItems.Length.ShouldBe(expectedItems.Length, $"{path}: array length differs");
            for (var i = 0; i < expectedItems.Length; i++)
            {
                CompareMemberNames(expectedItems[i], actualItems[i], $"{path}[{i}]");
            }

            return;
        }

        if (fixture.ValueKind == JsonValueKind.Null)
        {
            // A null in the fixture is a placeholder: the member must exist, its value is not pinned.
            return;
        }

        actual.ValueKind.ShouldNotBe(JsonValueKind.Object, $"{path}: the fixture holds a scalar, the answer an object");
        actual.ValueKind.ShouldNotBe(JsonValueKind.Array, $"{path}: the fixture holds a scalar, the answer an array");
    }
}
