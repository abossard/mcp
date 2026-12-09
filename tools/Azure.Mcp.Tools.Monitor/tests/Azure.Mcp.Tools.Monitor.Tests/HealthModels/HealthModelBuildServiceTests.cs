// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json.Nodes;
using Azure.Mcp.Tools.Monitor.Models.HealthModels;
using Azure.Mcp.Tools.Monitor.Services;
using Xunit;
using static Azure.Mcp.Tools.Monitor.Tests.HealthModels.HealthModelBuildFixture;

namespace Azure.Mcp.Tools.Monitor.Tests.HealthModels;

public class HealthModelBuildServiceTests
{
    private static Task<HealthModelBuildResult> Run(FakeHealthModelBuildClient client, string manifest) =>
        MonitorHealthModelBuildService.RunAsync(client, HealthModelBuildManifest.Parse(manifest), Model, TestContext.Current.CancellationToken);

    private static int Count(HealthModelBuildResult result, HealthModelBuildAction action) => result.Succeeded.Count(item => item.Action == action);

    [Fact]
    public async Task RunAsync_BuildsSubResourcesInAnExistingModel_AndIsDoneAfterOneRun()
    {
        var client = new FakeHealthModelBuildClient(new Dictionary<string, JsonObject>(StringComparer.Ordinal));
        var manifest = Manifest().ToJsonString();

        var built = await Run(client, manifest);
        Assert.Equal((54, 0, 54, 55), (Count(built, HealthModelBuildAction.Created), built.Errors.Count, client.Made("put").Count, client.Made("get").Count));
        Assert.Equal("get model/hm-test", client.Calls.First());
        Assert.DoesNotContain(client.Made("put"), call => call.StartsWith("model/", StringComparison.Ordinal));

        client.Calls.Clear();
        var again = await Run(client, manifest);
        Assert.Equal((54, 0, 0, 55), (Count(again, HealthModelBuildAction.Unchanged), again.Errors.Count, client.Made("put").Count, client.Made("get").Count));
    }

    [Fact]
    public async Task RunAsync_ReadsTheModelAndEachResourceItNames_AndNothingElse()
    {
        var client = new FakeHealthModelBuildClient(LiveModel());

        await Run(client, """{"entities":[{"name":"hm-test-flow-1","properties":{"displayName":"Flow"}}],"delete":{"relationships":["link-hm-test-resource-1"]}}""");

        Assert.Equal(
            ["entities/hm-test-flow-1", "model/hm-test", "relationships/link-hm-test-resource-1"],
            client.Made("get").Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task RunAsync_StopsAtOnce_WhenTheModelDoesNotExist()
    {
        var client = new FakeHealthModelBuildClient();

        var failure = await Assert.ThrowsAsync<ArgumentException>(() => Run(client, """{"entities":[{"name":"api"}],"delete":{"relationships":["old"]}}"""));

        Assert.Contains("Health model 'hm-test' must already exist", failure.Message, StringComparison.Ordinal);
        Assert.Contains("never creates or updates the parent health model", failure.Message, StringComparison.Ordinal);
        Assert.Equal(["get model/hm-test"], client.Calls);
    }

    [Fact]
    public async Task RunAsync_RequiresAnExistingModel_EvenWhenTheManifestNamesNothing()
    {
        var client = new FakeHealthModelBuildClient();

        var failure = await Assert.ThrowsAsync<ArgumentException>(() => Run(client, "{}"));

        Assert.Contains("must already exist", failure.Message, StringComparison.Ordinal);
        Assert.Equal(["get model/hm-test"], client.Calls);
    }

    [Theory]
    [InlineData("entities", "../api")]
    [InlineData("delete", "a/b")]
    public async Task RunAsync_RejectsPathChangingNames_BeforeCallingTheClient(string section, string name)
    {
        var client = new FakeHealthModelBuildClient(LiveModel());
        var manifest = section == "entities"
            ? new JsonObject { ["entities"] = new JsonArray(new JsonObject { ["name"] = name }) }.ToJsonString()
            : new JsonObject { ["delete"] = new JsonObject { ["relationships"] = new JsonArray(name) } }.ToJsonString();

        await Assert.ThrowsAsync<ArgumentException>(() => Run(client, manifest));
        Assert.Empty(client.Calls);
    }

    [Fact]
    public async Task RunAsync_DeletesAnEntity_AndLeavesItsRelationshipsToTheApi()
    {
        var client = new FakeHealthModelBuildClient(LiveModel());

        var result = await Run(client, """{"delete":{"entities":["hm-test-resource-1"]}}""");

        Assert.Equal([new HealthModelBuildSuccess("entities", "hm-test-resource-1", HealthModelBuildAction.Deleted)], result.Succeeded);
        Assert.Equal(["entities/hm-test-resource-1"], client.Made("delete"));
        Assert.DoesNotContain(Key(HealthModelKind.Relationships, "link-hm-test-resource-1"), client.Live.Keys);
    }

    [Fact]
    public async Task RunAsync_CountsAResourceThatIsAlreadyGone_AsDone()
    {
        var client = new FakeHealthModelBuildClient(LiveModel());

        var result = await Run(client, """{"delete":{"entities":["ghost"]}}""");

        Assert.Equal([new HealthModelBuildSuccess("entities", "ghost", HealthModelBuildAction.Unchanged)], result.Succeeded);
        Assert.Empty(client.Made("delete"));
    }

    [Fact]
    public async Task RunAsync_ReplacesAnArray_AndKeepsTheRestOfTheResource()
    {
        var client = new FakeHealthModelBuildClient(LiveModel());
        var entity = Key(HealthModelKind.Entities, EntityName("resource-1"));

        var result = await Run(client, """{"entities":[{"name":"hm-test-resource-1","properties":{"signalGroups":{"azureResource":{"signals":[]}}}}]}""");

        Assert.Equal([new HealthModelBuildSuccess("entities", EntityName("resource-1"), HealthModelBuildAction.Updated)], result.Succeeded);
        var properties = client.Live[entity]["properties"]!;
        Assert.True(properties["signalGroups"]!["azureResource"]!["signals"] is null or JsonArray { Count: 0 });
        Assert.Equal(("ui-angular", 40), (properties["displayName"]!.GetValue<string>(), properties["canvasPosition"]!["x"]!.GetValue<int>()));
    }

    [Fact]
    public async Task RunAsync_WritesBeforeItDeletes()
    {
        var client = new FakeHealthModelBuildClient(LiveModel());
        const string move = """{"relationships":[{"name":"moved","properties":{"parentEntityName":"hm-test-component-1-1","childEntityName":"hm-test-resource-2"}}],"delete":{"relationships":["link-hm-test-resource-2"]}}""";

        var result = await Run(client, move);

        Assert.Equal(["put relationships/moved", "delete relationships/link-hm-test-resource-2"], client.Calls.Where(call => !call.StartsWith("get", StringComparison.Ordinal)));
        Assert.Equal([HealthModelBuildAction.Created, HealthModelBuildAction.Deleted], result.Succeeded.Select(item => item.Action));
    }
}
