using System.Text.Json;
using Evidgate.Modules.Authoring.Trackers.Application;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>Bug status mapping from both providers and the display-url rule for the bug list and links.</summary>
public sealed class TrackerBugStatusTests
{
    [Theory]
    [InlineData("done", false)]
    [InlineData("new", true)]
    [InlineData("indeterminate", true)]
    [InlineData("unknown", null)]
    public void Jira_StatusCategory_MapsToIsOpen(string category, bool? expected)
    {
        using var document = JsonDocument.Parse($$"""
            {"id":"1","key":"DEMO-1","fields":{
              "summary":"Bug","issuetype":{"name":"Bug"},
              "status":{"statusCategory":{"key":"{{category}}"
              }
              }
              }
              }
            """);

        var issue = JiraIssueMapper.Map(document.RootElement, null, "https://acme.atlassian.net");

        issue.ShouldNotBeNull();
        issue.IsOpen.ShouldBe(expected);
    }

    [Fact]
    public void Jira_MissingStatus_LeavesIsOpenNull()
    {
        using var document = JsonDocument.Parse("""
            {"id":"1","key":"DEMO-1","fields":{"summary":"Bug","issuetype":{"name":"Bug"}}}
            """);

        JiraIssueMapper.Map(document.RootElement, null, null)!.IsOpen.ShouldBeNull();
    }

    [Theory]
    [InlineData("completed", false)]
    [InlineData("canceled", false)]
    [InlineData("duplicate", false)]
    [InlineData("started", true)]
    [InlineData("triage", true)]
    [InlineData("mystery", null)]
    public void Linear_StateType_MapsToIsOpen(string type, bool? expected)
    {
        using var document = JsonDocument.Parse($$"""
            {"id":"1","identifier":"ENG-1","title":"Bug","description":"d","url":"https://linear.app/acme/issue/ENG-1",
             "state":{"type":"{{type}}"
             },"labels":{"nodes":[{"name":"Bug"}]
             }
             }
            """);

        LinearIssueMapper.TryMap(document.RootElement, null, out var issue).ShouldBeTrue();

        issue!.IsOpen.ShouldBe(expected);
    }

    [Theory]
    [InlineData("jira_cloud", "https://acme.atlassian.net/browse/BUG-1", "https://acme.atlassian.net/browse/BUG-1")]
    [InlineData("jira_cloud", "http://acme.atlassian.net/browse/BUG-1", null)]
    [InlineData("jira_cloud", "https://evil.example/browse/BUG-1", null)]
    [InlineData("jira_cloud", "https://atlassian.net/browse/BUG-1", null)]
    [InlineData("linear", "https://linear.app/acme/issue/ENG-1", "https://linear.app/acme/issue/ENG-1")]
    [InlineData("linear", "https://evil.linear.app/issue/ENG-1", null)]
    [InlineData("linear", "https://www.linear.app/issue/ENG-1", null)]
    [InlineData("linear", "https://user@linear.app/issue/ENG-1", null)]
    public void DisplayUrl_AllowsOnlyHttpsOnProviderHost(string provider, string url, string? expected) =>
        TrackerDisplayUrl.For(provider, url).ShouldBe(expected);
}
