using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Generation;
using Evidgate.Modules.Authoring.Infrastructure.Intake.Jobs;
using Evidgate.Modules.Evidence.Application;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using Fx = Tenancy.IntegrationTests.AuthoringExtractionFixtures;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The member upload chain over HTTP: upload-url, the presigned PUT, complete, the scan task answering, an intake of
/// each kind, and a generation started from the document intake with the recording provider.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AuthoringInputUploadTests(PostgresTenancyFixture fixture, SeaweedFsStore store)
    : AuthoringGenerationTestBase(fixture), IClassFixture<SeaweedFsStore>
{
    private const string ExtractTask = "authoring_intake_extract";

    [Fact]
    public async Task MemberUploadsDocumentAndImage_ThenIntakesAndGenerationRunOverHttp()
    {
        var spy = new SpyGateway();
        await using var world = await StartAsync(spy);
        var docxBody = Fx.Docx("The checkout screen shows the order total in the header.");
        var pdfBody = Fx.Pdf(["The cart badge shows the item count."]);
        var pngBody = AuthoringInputUploadWorld.Png();

        var (docx, docxDone) = await UploadAndScanAsync(world, "requirement_document", AuthoringInputUploadWorld.DocxType, docxBody);
        docxDone.Text("state").ShouldBe("ready");
        docxDone.Text("scan_state").ShouldBe("clean");

        var (pdf, pdfDone) = await UploadAndScanAsync(world, "requirement_document", AuthoringInputUploadWorld.PdfType, pdfBody);
        pdfDone.Text("state").ShouldBe("ready");

        var (png, pngDone) = await UploadAndScanAsync(world, "requirement_image", AuthoringInputUploadWorld.PngType, pngBody);
        pngDone.Text("state").ShouldBe("ready");

        var docxIntake = await CreateIntakeAndExtractAsync(world, "docx", docx, withNode: true);
        var pdfIntake = await CreateIntakeAndExtractAsync(world, "pdf", pdf, withNode: true);
        var imageIntake = await world.CreateIntakeAsync(new { kind = "image", artifact_id = png });
        imageIntake.Status.ShouldBe(HttpStatusCode.Created, imageIntake.ErrorMessage);
        var imageView = await ReadIntakeAsync(world, imageIntake.Id("intake_id"));
        imageView.Status.ShouldBe(HttpStatusCode.OK, imageView.ErrorMessage);
        imageView.Text("state").ShouldBe("ready");

        var template = await SeedRoleTemplateAsync(world);
        var body = new Dictionary<string, object?>
        {
            ["action"] = "checklist",
            ["intake_id"] = docxIntake,
            ["feature_node_id"] = world.Node,
            ["role_profile_ref"] = new { profile_id = template, version_no = 1, source = "seed" },
        };
        var created = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.Project}/authoring/generations",
            world.Founder,
            body,
            NewKey());
        created.Status.ShouldBe(HttpStatusCode.Accepted, created.ErrorMessage);
        var generation = created.Id("generation_id");
        AuthoringLlmCall? sent = null;
        spy.OnInvoke = call =>
        {
            sent = call;
            return Task.CompletedTask;
        };

        await RunGenerationAsync(world, generation);

        var detail = await world.Client.SendAsync(
            HttpMethod.Get,
            $"/v1/projects/{world.Project}/authoring/generations/{generation}",
            world.Founder);
        detail.Status.ShouldBe(HttpStatusCode.OK, detail.ErrorMessage);
        detail.Text("state").ShouldBe("succeeded");
        spy.InvokeCalls.ShouldBe(1, "the mock provider answers the one generation call");
        sent.ShouldNotBeNull();
        sent.Inputs.ShouldContain(input => input.Text.Contains("order total in the header", StringComparison.Ordinal));
    }

    private async Task<AuthoringInputUploadWorld> StartAsync(SpyGateway spy)
    {
        var spyHolder = spy;
        var world = await AuthoringInputUploadWorld.StartAsync(
            Fixture,
            store,
            services =>
            {
                var configuration = new ConfigurationBuilder().AddInMemoryCollection(store.Configuration()).Build();
                services.AddAuthoringIntakeJobs();
                services.AddEvidgateTasks(configuration);
                services.Configure<GenerationRoutingOptions>(options =>
                {
                    options.SmallModel = "small-model";
                    options.LargeModel = "large-model";
                    options.SmallMaxInputChars = 20000;
                    options.SmallMaxScopeItems = 40;
                });
                services.AddAuthoringGenerationJobs();
                services.AddSingleton<IAuthoringLlmGateway>(spyHolder);
            });
        spy.PersistCall = call => Fixture.ExecuteAsync(
            world.Database,
            $"""
             insert into public.healing_llm_call (id, org_id, project_id, purpose, model, prompt_version, status)
             values ('{call.CallId!.Value}', '{world.Org}', '{world.Project}', 'authoring_generation',
                     '{call.Model}', '{call.PromptVersion}', 'ok');
             """);
        return world;
    }

    /// <summary>Uploads, completes, runs the secret scan the complete enqueued, and reads the view back.</summary>
    private async Task<(Guid Artifact, ApiAnswer View)> UploadAndScanAsync(
        AuthoringInputUploadWorld world,
        string kind,
        string mediaType,
        byte[] body)
    {
        var (artifact, completed) = await world.UploadAsync(kind, mediaType, body);
        completed.Text("state").ShouldBe("ready");
        completed.Text("scan_state").ShouldBe("pending", "the scan task has not answered yet");

        await RunScanAsync(world, artifact);

        var view = await world.GetAsync(artifact);
        view.Status.ShouldBe(HttpStatusCode.OK, view.ErrorMessage);
        view.Text("state").ShouldBe("ready");
        view.Text("scan_state").ShouldNotBe("pending");
        view.Text("failure_code").ShouldBeNull();
        (await store.ExistsAsync(await world.FinalKeyAsync(artifact))).ShouldBeTrue();
        return (artifact, view);
    }

    private async Task<Guid> CreateIntakeAndExtractAsync(
        AuthoringInputUploadWorld world,
        string kind,
        Guid artifact,
        bool withNode)
    {
        object body = withNode
            ? new { kind, feature_node_id = world.Node, artifact_id = artifact }
            : new { kind, artifact_id = artifact };
        var created = await world.CreateIntakeAsync(body);
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        created.Text("state").ShouldBe("received");
        var intake = created.Id("intake_id");

        var payload = await Fixture.ScalarAsync<string>(
            world.Database,
            $"select payload::text from public.outbox where org_id = '{world.Org}' and task_type = '{ExtractTask}' and aggregate_id = '{intake}'");
        var registry = world.Api.Services.GetRequiredService<ITaskHandlerRegistry>();
        registry.TryGet(ExtractTask, out var invoker).ShouldBeTrue();
        await invoker!.InvokeWithoutScopeAsync(payload, world.Org, Token);

        var view = await ReadIntakeAsync(world, intake);
        view.Status.ShouldBe(HttpStatusCode.OK, view.ErrorMessage);
        view.Text("state").ShouldBe("ready");
        return intake;
    }

    private static Task<ApiAnswer> ReadIntakeAsync(AuthoringInputUploadWorld world, Guid intake) =>
        world.Client.SendAsync(HttpMethod.Get, $"/v1/projects/{world.Project}/authoring/intakes/{intake}", world.Founder);

    private async Task<Guid> SeedRoleTemplateAsync(AuthoringInputUploadWorld world)
    {
        var template = Guid.CreateVersion7();
        using var document = JsonDocument.Parse(ProfileJson);
        var hash = RoleProfileDocument.Parse(document.RootElement, "/content").Document!.ContentHash(false);
        var seedCode = NewSeedCode();
        await Fixture.ExecuteAsync(
            world.Database,
            $"""
             insert into public.role_prompt_template
                 (id, seed_code, seed_version, output_kind, locale, body, profile_defaults, content_hash, provenance)
             values ('{template}', '{seedCode}', 1, 'checklist', 'en', 'body', '{ProfileJson}'::jsonb, '{hash}', 'seed');
             """);
        return template;
    }

    private static async Task RunGenerationAsync(AuthoringInputUploadWorld world, Guid generation)
    {
        await using var scope = world.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<GenerationRunJob>().RunAsync(generation, world.Org, Token);
    }

    private static async Task RunScanAsync(AuthoringInputUploadWorld world, Guid artifact)
    {
        var services = world.Api.Services;
        var handler = new RunArtifactSecretScanHandler(
            services.GetRequiredService<ITenantScopeFactory>(),
            services.GetRequiredService<ITenantDbContextFactory<EvidenceDbContext>>(),
            services.GetRequiredService<ITenantDb>(),
            services.GetRequiredService<IObjectStorage>(),
            services.GetRequiredService<IParsing>(),
            NullLogger<RunArtifactSecretScanHandler>.Instance);
        var invoker = new TransactionlessTaskHandlerAdapter<RunArtifactSecretScanPayload>(handler);
        await invoker.InvokeWithoutScopeAsync(
            JsonSerializer.Serialize(new { artifact_id = artifact }), world.Org, Token);
    }
}
