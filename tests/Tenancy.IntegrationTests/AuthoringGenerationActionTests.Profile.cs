using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>Which role profile and settings a rebuild and a translate record.</summary>
public sealed partial class AuthoringGenerationActionTests
{
    [Fact]
    public async Task Translate_TakesNoRoleProfileAndNoRunNote()
    {
        await WithWorldAsync(async (world, client) =>
        {
            await SeedLanguagesAsync(world, "en", "vi");
            var source = await SeedDraftItemAsync(world, "Pay the cart", state: "active", source: "manual");
            var body = ActionBody("translate", world.Template, ItemIds, [source], targetLanguage: "vi");
            body["run_note"] = "Keep it short";
            Refusal(await PostAsync(world, client, body)).ShouldBe(("/run_note", "not_supported"));

            body.Remove("run_note");
            world.Spy.Content = ItemsAnswer("Thanh toán giỏ hàng");
            var generation = await RunActionAsync(world, client, body);

            (await ScalarStringAsync(
                world,
                $"select concat_ws('|', state, role_profile_ref ->> 'source') from public.authoring_generation where id = '{generation:D}'"))
                .ShouldBe("succeeded|none");
            (await CountWhereAsync(world, "role_profile_use", $"ai_run_id = '{generation:D}'")).ShouldBe(0);
            (await CountWhereAsync(world, "ai_settings_use", $"ai_run_id = '{generation:D}'")).ShouldBe(1);
        });
    }

    [Fact]
    public async Task Estimate_RefusesTheRoleTextACreateRefuses()
    {
        await WithWorldAsync(async (world, client) =>
        {
            var body = GenerationBody(world, note: "qa%40example.com");
            Refusal(await EstimateAsync(world, client, body)).ShouldBe(("/run_note", "redaction_blocked"));

            body["run_note"] = "password: Hunter" + "2!2024";
            Refusal(await EstimateAsync(world, client, body)).ShouldBe(("/run_note", "secret_value_detected"));

            body["run_note"] = new string('a', 493) + " a@b.co";
            Refusal(await EstimateAsync(world, client, body)).ShouldBe(("/run_note", "too_long"));

            body["run_note"] = "Keep it short";
            body.Remove("role_profile_ref");
            Refusal(await EstimateAsync(world, client, body)).ShouldBe(("/run_note", "role_profile_required"));

            body.Remove("run_note");
            body["role_profile_ref"] = new { };
            Refusal(await EstimateAsync(world, client, body)).ShouldBe(("/role_profile_ref", "required"));
            Refusal(await PostAsync(world, client, body)).ShouldBe(("/role_profile_ref", "required"));
        }, RealRedaction);
    }

    [Fact]
    public async Task Rebuild_RecordsTheProfileAndSettingsCurrentAtRebuildTime()
    {
        await WithWorldAsync(async (world, client) =>
        {
            await SeedSettingsAsync(world, 1, "payment", "cart");
            var item = await SeedDraftItemAsync(world, "First draft");
            await SeedSettingsAsync(world, 2, "refund", "cart");
            world.Spy.Content = ItemsAnswer("Rebuilt");

            var generation = await RunActionAsync(world, client, ActionBody("rebuild", world.Template, ItemIds, [item]));

            (await ScalarStringAsync(
                world,
                $"select concat_ws('|', source, version_no) from public.ai_settings_use where ai_run_id = '{generation:D}'"))
                .ShouldBe("saved|2");
            (await ScalarStringAsync(
                world,
                $"select concat_ws('|', source, profile_id) from public.role_profile_use where ai_run_id = '{generation:D}'"))
                .ShouldBe($"seed|{world.Template:D}");
        });
    }
}
