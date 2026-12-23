using System.Diagnostics;
using Evidgate.Modules.Identity.Login.MagicLink;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.MagicLink.Http;

/// <summary>
/// Acceptance (a): member, unknown, disabled, no membership, shared address and per-address throttled all
/// receive the same 202 body, headers, cookie shape and counted statement sequence, and the median request
/// latency (200 samples) is within a wide clock tolerance.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MagicLinkHttpParityTests(DatabaseFixture fixture) : MagicLinkHttpTestBase(fixture)
{
    [Fact]
    public async Task Every_Address_Gets_The_Same_202_Headers_Cookie_Shape_And_Counted_Statements()
    {
        var mail = new CapturingMagicLinkMail();
        using var host = MagicLinkHttpHost.Start(Fixture, mail: mail);
        using var client = host.CreateClient();

        var member = "member-a@example.test";
        var shared = "shared-a@example.test";
        await SeedActiveMemberAsync(member);
        await SeedActiveMemberAsync("disabled-a@example.test");
        await OwnerExecuteAsync(
            "update public.\"user\" set status = 'disabled' where email = @email",
            [("email", "disabled-a@example.test")]);
        await SeedUserAsync("nomember-a@example.test");
        await SeedActiveMemberAsync(shared);
        await SeedActiveMemberAsync(shared);
        var throttled = "throttled-a@example.test";
        await SeedActiveMemberAsync(throttled);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var prior = await RequestAsync(client, throttled);
            prior.StatusCode.ShouldBe(System.Net.HttpStatusCode.Accepted);
        }

        var cases = new (string Name, string Address, bool Issued)[]
        {
            ("member", member, true),
            ("unknown", "unknown-a@example.test", false),
            ("disabled", "disabled-a@example.test", false),
            ("no_membership", "nomember-a@example.test", false),
            ("shared", shared, false),
            ("throttled", throttled, false),
        };

        IReadOnlyList<string>? baseline = null;
        foreach (var (name, address, issued) in cases)
        {
            host.Statements.Clear();
            mail.Clear();
            using var response = await RequestAsync(client, address);

            response.StatusCode.ShouldBe(System.Net.HttpStatusCode.Accepted, name);
            (await response.Content.ReadAsStringAsync(Token)).Trim().ShouldBe("{}", name);
            response.Headers.CacheControl?.NoStore.ShouldBe(true, name);
            response.Content.Headers.ContentType?.MediaType.ShouldBe("application/json", name);
            AssertMagicCookieShape(response);
            mail.Messages.Count.ShouldBe(issued ? 1 : 0, name + ": only the eligible single-account address gets mail");

            var statements = CountedStatements(host.Statements);
            if (baseline is null)
            {
                baseline = statements;
            }
            else
            {
                statements.ShouldBe(baseline, name + ": same counted statement sequence");
            }
        }

        baseline.ShouldNotBeEmpty();
        baseline!.Count(statement => statement.Contains("magic_link_issue", StringComparison.OrdinalIgnoreCase))
            .ShouldBe(1, "one magic_link_issue statement per request");
    }

    [Fact]
    public async Task Median_Request_Latency_Is_Within_A_Wide_Tolerance()
    {
        var mail = new CapturingMagicLinkMail();
        using var host = MagicLinkHttpHost.Start(Fixture, mail: mail);
        using var client = host.CreateClient();
        var member = "member-timing@example.test";
        await SeedActiveMemberAsync(member);
        const int samples = 200;

        var memberSamples = new List<TimeSpan>(samples);
        var unknownSamples = new List<TimeSpan>(samples);
        var watch = new Stopwatch();

        for (var sample = 0; sample < samples; sample++)
        {
            // Without this every member sample after the third would measure the throttled path.
            await OwnerExecuteAsync("delete from public.magic_link_throttle", []);

            watch.Restart();
            using (var response = await RequestAsync(client, member))
            {
                response.StatusCode.ShouldBe(System.Net.HttpStatusCode.Accepted);
            }

            memberSamples.Add(watch.Elapsed);

            watch.Restart();
            using (var response = await RequestAsync(client, "unknown-timing@example.test"))
            {
                response.StatusCode.ShouldBe(System.Net.HttpStatusCode.Accepted);
            }

            unknownSamples.Add(watch.Elapsed);
        }

        mail.Messages.Count.ShouldBe(samples, "every member sample issued a link");
        var memberMedian = Median(memberSamples);
        var unknownMedian = Median(unknownSamples);
        (memberMedian - unknownMedian).Duration().ShouldBeLessThanOrEqualTo(
            TimeSpan.FromMilliseconds(100),
            $"member median {memberMedian.TotalMilliseconds:F1} ms, unknown median {unknownMedian.TotalMilliseconds:F1} ms");
    }

    private static TimeSpan Median(List<TimeSpan> samples)
    {
        samples.Sort();
        return samples[samples.Count / 2];
    }
}

/// <summary>
/// Acceptance (e): per-address overrun is silent (all 202, only three messages), and the per-IP budget answers
/// 429 with Retry-After while two parallel requests are both counted.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MagicLinkHttpThrottleTests(DatabaseFixture fixture) : MagicLinkHttpTestBase(fixture)
{
    [Fact]
    public async Task Per_Address_Overrun_Is_Silent_And_Sends_Only_Three_Messages()
    {
        var mail = new CapturingMagicLinkMail();
        using var host = MagicLinkHttpHost.Start(Fixture, mail: mail);
        using var client = host.CreateClient();
        var address = NewAddress("address-limit");
        await SeedActiveMemberAsync(address);

        for (var attempt = 0; attempt < 4; attempt++)
        {
            using var response = await RequestAsync(client, address);
            response.StatusCode.ShouldBe(System.Net.HttpStatusCode.Accepted, "attempt " + attempt);
            AssertMagicCookieShape(response);
        }

        mail.Messages.Count.ShouldBe(3, "the fourth request is throttled silently: same 202, no fourth link");
    }

    [Fact]
    public async Task Per_Ip_Budget_Answers_429_With_Retry_After_And_Counts_Two_Parallel_Requests()
    {
        var mail = new CapturingMagicLinkMail();
        using var host = MagicLinkHttpHost.Start(Fixture, mail: mail, requestLimit: 2);
        using var first = host.CreateClient();
        using var second = host.CreateClient();
        var a = NewAddress("parallel-a");
        var b = NewAddress("parallel-b");
        await SeedActiveMemberAsync(a);
        await SeedActiveMemberAsync(b);

        var parallel = await Task.WhenAll(RequestAsync(first, a), RequestAsync(second, b));
        parallel.ShouldAllBe(response => response.StatusCode == System.Net.HttpStatusCode.Accepted);
        foreach (var response in parallel)
        {
            response.Dispose();
        }

        using var third = await RequestAsync(first, NewAddress("over-ip"));
        third.StatusCode.ShouldBe(System.Net.HttpStatusCode.TooManyRequests);
        third.Headers.GetValues("Retry-After").ShouldHaveSingleItem();
        (await ErrorCodeAsync(third)).ShouldBe("rate_limited");
        mail.Messages.Count.ShouldBe(2, "only the two admitted requests reached the mail seam");
    }
}
