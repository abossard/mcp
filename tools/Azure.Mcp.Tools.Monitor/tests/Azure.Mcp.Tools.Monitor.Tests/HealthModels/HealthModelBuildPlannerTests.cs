// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json.Nodes;
using Azure.Mcp.Tools.Monitor.Models.HealthModels;
using Azure.Mcp.Tools.Monitor.Services;
using Xunit;
using static Azure.Mcp.Tools.Monitor.Tests.HealthModels.HealthModelBuildFixture;

namespace Azure.Mcp.Tools.Monitor.Tests.HealthModels;

public class HealthModelBuildPlannerTests
{
    private const string Signal = """{"signalKind":"AzureResourceMetric","name":"workload-metric","metricNamespace":"Microsoft.App/containerApps","metricName":"CpuPercentage","timeGrain":"PT5M","aggregationType":"Average","displayName":"CpuPercentage","refreshInterval":"PT5M","evaluationRules":{"unhealthyRule":{"operator":"GreaterThan","threshold":90}}}""";

    private static List<string> Labels(List<HealthModelBuildStep> plan, HealthModelBuildAction action) =>
        [.. plan.Where(step => step.Action == action).Select(step => Key(step.Kind, step.Name)).Order(StringComparer.Ordinal)];

    private static string? At(JsonNode? node, string path)
    {
        foreach (var segment in path.Split('.'))
        {
            node = int.TryParse(segment, out var index) ? (node as JsonArray)?[index] : (node as JsonObject)?[segment];
        }

        return node?.ToJsonString();
    }

    [Fact]
    public void Plan_CreatesFreshSubResources_AndAddsNothingToCanvasPositions()
    {
        var plan = Plan(Manifest().ToJsonString());

        Assert.All(plan, step => Assert.Equal(HealthModelBuildAction.Created, step.Action));
        Assert.Equal(
            [(HealthModelKind.AuthenticationSettings, 1), (HealthModelKind.Entities, 27), (HealthModelKind.Relationships, 26)],
            plan.GroupBy(step => step.Kind).Select(group => (group.Key, group.Count())));
        Assert.All(plan.Where(step => step.Kind == HealthModelKind.Entities), step => Assert.Null(step.Body!["properties"]!["canvasPosition"]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Plan_FindsNothingToDo_WhenTheLiveModelAlreadyMatches(bool positions)
    {
        var plan = Plan(Manifest(positions).ToJsonString(), LiveModel());

        Assert.Equal(1 + 27 + 26, plan.Count);
        Assert.All(plan, step => Assert.Equal(HealthModelBuildAction.Unchanged, step.Action));
    }

    [Theory]
    [InlineData("""{"entities":[{"name":"hm-test-resource-1","properties":{"displayName":"Angular UI"}}]}""", "hm-test-resource-1", "properties.displayName", "\"Angular UI\"")]
    [InlineData("""{"entities":[{"name":"hm-test-resource-1","properties":{"tags":{"purpose":"test"}}}]}""", "hm-test-resource-1", "properties.tags.purpose", "\"test\"")]
    [InlineData("""{"entities":[{"name":"hm-test-resource-1","properties":{"canvasPosition":{"x":100}}}]}""", "hm-test-resource-1", "properties.canvasPosition", """{"x":100,"y":550}""")]
    [InlineData("""{"entities":[{"name":"hm-test-resource-1","properties":{"signalGroups":{"azureResource":{"signals":[SIGNAL]}}}}]}""", "hm-test-resource-1", "properties.signalGroups.azureResource.signals.0.evaluationRules.unhealthyRule.threshold", "90")]
    [InlineData("""{"entities":[{"name":"hm-test-resource-1","properties":{"signalGroups":{"azureResource":{"signals":[]}}}}]}""", "hm-test-resource-1", "properties.signalGroups.azureResource.signals", "[]")]
    [InlineData("""{"entities":[{"name":"hm-test-resource-1","properties":{"signalGroups":{"azureResource":{"signals":null}}}}]}""", "hm-test-resource-1", "properties.signalGroups.azureResource.signals", null)]
    [InlineData("""{"entities":[{"name":"hm-test-flow-1","properties":{"signalGroups":{"dependencies":{"ignoreUnknown":true}}}}]}""", "hm-test-flow-1", "properties.signalGroups.dependencies.ignoreUnknown", "true")]
    public void Plan_MergesAPartialResourceIntoTheLiveOne(string manifest, string name, string path, string? expected)
    {
        var plan = Plan(manifest.Replace("SIGNAL", Signal, StringComparison.Ordinal), LiveModel());

        var step = Assert.Single(plan, step => step.Action != HealthModelBuildAction.Unchanged);
        Assert.Equal((name, HealthModelBuildAction.Updated, expected), (step.Name, step.Action, At(step.Body, path)));
    }

    [Fact]
    public void Plan_RemovingAChildTagTwice_IsIdempotent()
    {
        const string Manifest = """{"entities":[{"name":"hm-test-resource-1","properties":{"tags":{"purpose":null}}}]}""";
        var tagged = LiveModel();
        var resource = tagged[Key(HealthModelKind.Entities, EntityName("resource-1"))];
        resource["properties"]!["tags"] = new JsonObject { ["purpose"] = "test" };

        var removed = Assert.Single(Plan(Manifest, tagged));
        Assert.Equal(HealthModelBuildAction.Updated, removed.Action);
        Assert.Null(removed.Body!["properties"]!["tags"]!["purpose"]);

        var repeated = Assert.Single(Plan(Manifest, LiveModel()));
        Assert.Equal(HealthModelBuildAction.Unchanged, repeated.Action);
    }

    [Theory]
    [InlineData("""{"entities":[{"name":"hm-test-flow-1","properties":{"purpose":"Entry point"}}]}""", "entities/hm-test-flow-1: CloudHealth API 2026-11-01 does not support property 'properties.purpose'.")]
    [InlineData("""{"entities":[{"name":"hm-test-flow-1","properties":{"Tags":{"purpose":"production"}}}]}""", "entities/hm-test-flow-1: CloudHealth API 2026-11-01 does not support property 'properties.Tags.purpose'.")]
    [InlineData("""{"relationships":[{"name":"link-hm-test-flow-1","properties":{"impact":"Limited"}}]}""", "does not support property 'properties.impact'.")]
    [InlineData("""{"entities":[{"name":"hm-test-flow-1","properties":{"displayName":5}}]}""", "entities/hm-test-flow-1 is not a valid object")]
    public void Plan_RefusesWhatItCannotSend_AndNamesIt(string manifest, string expected)
    {
        var failure = Assert.Throws<ArgumentException>(() => Plan(manifest, LiveModel()));

        Assert.StartsWith("The --manifest value is invalid.", failure.Message, StringComparison.Ordinal);
        Assert.Contains(expected, failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2, "entities/a: CloudHealth API 2026-11-01 does not support property 'properties.x'. Correct or remove it. entities/b: CloudHealth API 2026-11-01 does not support property 'properties.x'.")]
    [InlineData(10, "(2 more)")]
    public void Plan_NamesTheMistakesOfAWholeManifest_InOneError(int mistakes, string expected)
    {
        var entities = Enumerable.Range(0, mistakes).Select(index => """{"name":"NAME","properties":{"x":1}}""".Replace("NAME", ((char)('a' + index)).ToString(), StringComparison.Ordinal));

        var failure = Assert.Throws<ArgumentException>(() => Plan("""{"entities":[ENTITIES]}""".Replace("ENTITIES", string.Join(',', entities), StringComparison.Ordinal), LiveModel()));

        Assert.Contains(expected, failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"entities":[{"name":"c1","properties":{"displayName":"Short name"}}]}""", "Created:entities/c1")]
    [InlineData("""{"relationships":[{"name":"new-link","properties":{"parentEntityName":"hm-test-flow-1","childEntityName":"ghost"}}]}""", "Created:relationships/new-link")]
    [InlineData("""{"delete":{"authenticationSettings":["auth-system"]}}""", "Deleted:authenticationSettings/auth-system")]
    public void Plan_LeavesTheApisRulesToTheApi(string manifest, string expected)
    {
        var plan = Plan(manifest, LiveModel());

        Assert.Equal(expected, string.Join(',', plan.Where(step => step.Action != HealthModelBuildAction.Unchanged).Select(step => $"{step.Action}:{Key(step.Kind, step.Name)}")));
    }

    [Fact]
    public void Plan_AcceptsAResourceAsTheServiceReturnsIt()
    {
        var live = LiveModel();
        var entity = (JsonObject)live[Key(HealthModelKind.Entities, EntityName("resource-1"))].DeepClone();
        entity["type"] = "Microsoft.CloudHealth/healthmodels/entities";
        entity["systemData"] = new JsonObject { ["createdBy"] = "someone" };
        entity["properties"]!["signalGroups"]!["azureResource"]!["signals"]![0]!["status"] = new JsonObject { ["healthState"] = "Healthy", ["value"] = 1 };

        // The test includes a field that a later API can set. The current SDK does not recognize that field.
        live[Key(HealthModelKind.Entities, EntityName("resource-1"))]["properties"]!["addedLater"] = "by the service";
        entity["properties"]!["addedLater"] = "by the service";

        var plan = Plan(new JsonObject { ["entities"] = new JsonArray(entity) }.ToJsonString(), live);

        Assert.Equal(HealthModelBuildAction.Unchanged, Assert.Single(plan).Action);
    }

    [Theory]
    [InlineData("""{"delete":{"relationships":["link-hm-test-resource-1","never-there"]}}""", "relationships/link-hm-test-resource-1", "relationships/never-there")]
    [InlineData("""{"delete":{"entities":["hm-test-resource-1"]}}""", "entities/hm-test-resource-1", "")]
    [InlineData("""{"delete":{"signalDefinitions":["gone"],"authenticationSettings":["auth-system"],"discoveryRules":["nope"]}}""", "authenticationSettings/auth-system", "discoveryRules/nope,signalDefinitions/gone")]
    public void Plan_DeletesWhatIsLive_AndFindsNothingToDoForWhatIsGone(string manifest, string deleted, string unchanged)
    {
        var plan = Plan(manifest, LiveModel());

        Assert.Equal(deleted, string.Join(',', Labels(plan, HealthModelBuildAction.Deleted)));
        Assert.Equal(unchanged, string.Join(',', Labels(plan, HealthModelBuildAction.Unchanged)));
        Assert.All(plan.Where(step => step.Action == HealthModelBuildAction.Deleted), step => Assert.Null(step.Body));
    }
}
