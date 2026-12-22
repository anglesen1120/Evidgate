using System.Reflection;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.Modules.Authoring.Trackers.Application;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>Every import step needs the project grant; the page apply has no route test of its own.</summary>
public sealed class TrackerImportPermissionTests
{
    [Theory]
    [InlineData(typeof(BeginTrackerReadQueryHandler))]
    [InlineData(typeof(BeginTrackerImportCommandHandler))]
    [InlineData(typeof(ApplyTrackerImportPageCommandHandler))]
    public void Handler_DemandsProjectWrite(Type handler)
    {
        var attributes = handler.GetCustomAttributes<PermissionAttribute>(inherit: false).ToList();

        attributes.Select(attribute => attribute.Permission).ShouldBe(["project:write"]);
    }
}
