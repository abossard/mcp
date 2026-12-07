// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json.Nodes;
using Azure.Mcp.Tools.Monitor.Models.HealthModels;
using Azure.Mcp.Tools.Monitor.Services;
using Xunit;

namespace Azure.Mcp.Tools.Monitor.Tests.HealthModels;

public class HealthModelBuildManifestTests
{
    [Fact]
    public void Parse_ReadsChildWritesAndDeletes()
    {
        var manifest = HealthModelBuildManifest.Parse(
            """
            {
              "entities": [ { "name": "api", "properties": { "displayName": "API" } }, ],
              "delete": { "relationships": ["old"], "signalDefinitions": [] }
            }
            """);

        Assert.Equal([(HealthModelKind.Entities, "api")], manifest.Writes.Select(item => (item.Kind, item.Name)));
        Assert.Equal([(HealthModelKind.Relationships, "old")], manifest.Deletes);
    }

    [Theory]
    [InlineData("{", "contains invalid JSON")]
    [InlineData("[]", "must be a JSON object")]
    [InlineData("""{"nope":1}""", "'nope' is not a manifest section")]
    [InlineData("""{"3":[]}""", "'3' is not a manifest section")]
    [InlineData("""{"patches":[]}""", "'patches' is not a manifest section")]
    [InlineData("""{"entities":[],"Entities":[]}""", "'entities' is in the manifest twice")]
    [InlineData("""{"delete":{},"Delete":{}}""", "'delete' is in the manifest twice")]
    [InlineData("""{"entities":{}}""", "entities section must contain an array of objects")]
    [InlineData("""{"entities":[{"name":""}]}""", "entities[0] entry must be an object with a name")]
    [InlineData("""{"entities":[{"properties":{}}]}""", "entities[0] entry must be an object with a name")]
    [InlineData("""{"entities":[{"name":"api"},{"name":"API"}]}""", "entities/api is in the manifest twice")]
    [InlineData("""{"delete":{"entities":["api","API"]}}""", "entities/api is in the manifest twice")]
    [InlineData("""{"delete":[]}""", "delete property must be an object")]
    [InlineData("""{"delete":{"3":["api"]}}""", "delete.3 property does not identify a resource kind that can be deleted")]
    [InlineData("""{"delete":{"model":true}}""", "delete.model property is not supported")]
    [InlineData("""{"delete":{"healthModel":["shop"]}}""", "delete.healthModel property is not supported")]
    [InlineData("""{"delete":{"entities":"a"}}""", "delete.entities property must be an array of names")]
    [InlineData("""{"entities":[{"name":"api"}],"delete":{"entities":["API"]}}""", "The manifest requests both a write and a delete for entities/api.")]
    [InlineData("""{"entities":[],"entities":[{"name":"x"}]}""", "Duplicate property 'entities'")]
    [InlineData("""{"entities":[{"name":"x","name":"y"}]}""", "Duplicate property 'name'")]
    [InlineData("""{"authenticationSettings,signalDefinitions":[{"name":"web"}]}""", "'authenticationSettings,signalDefinitions' is not a manifest section")]
    [InlineData("""{"delete":{"authenticationSettings,signalDefinitions":["web"]}}""", "delete.authenticationSettings,signalDefinitions property does not identify a resource kind that can be deleted")]
    public void Parse_NamesWhatIsWrong(string json, string expected)
    {
        var failure = Assert.Throws<ArgumentException>(() => HealthModelBuildManifest.Parse(json));

        Assert.StartsWith("The --manifest value is invalid.", failure.Message);
        Assert.Contains(expected, failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("model")]
    [InlineData("Model")]
    [InlineData("healthModel")]
    [InlineData("HealthModel")]
    public void Parse_RejectsParentModelSections(string section)
    {
        var json = new JsonObject { [section] = new JsonObject() }.ToJsonString();
        var failure = Assert.Throws<ArgumentException>(() => HealthModelBuildManifest.Parse(json));

        Assert.StartsWith("The --manifest value is invalid.", failure.Message);
        Assert.Contains($"The '{section}' section is not supported.", failure.Message, StringComparison.Ordinal);
        Assert.Contains("only changes sub-resources of an existing health model", failure.Message, StringComparison.Ordinal);
        Assert.Contains("never creates or updates the parent health model", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("c1")]
    [InlineData("my_api")]
    [InlineData("a.b")]
    public void Parse_AcceptsSinglePathSegmentNames(string name)
    {
        var manifest = HealthModelBuildManifest.Parse(new JsonObject
        {
            ["entities"] = new JsonArray(new JsonObject { ["name"] = name }),
            ["delete"] = new JsonObject { ["relationships"] = new JsonArray(name) },
        }.ToJsonString());

        Assert.Equal(name, Assert.Single(manifest.Writes).Name);
        Assert.Equal(name, Assert.Single(manifest.Deletes).Name);
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a?b")]
    [InlineData("a#b")]
    [InlineData("%2e%2e")]
    [InlineData("a\0b")]
    public void Parse_RefusesNamesThatCanChangeTheRequestPath(string name)
    {
        var json = new JsonObject
        {
            ["entities"] = new JsonArray(new JsonObject { ["name"] = name }),
            ["delete"] = new JsonObject { ["relationships"] = new JsonArray(name) },
        }.ToJsonString();

        var message = Assert.Throws<ArgumentException>(() => HealthModelBuildManifest.Parse(json)).Message;

        Assert.Contains("must be a single non-empty path segment", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_RefusesAManifestThatIsTooLarge()
    {
        var tooLong = "{\"entities\":[]}" + new string(' ', HealthModelBuildManifest.MaxLength);

        Assert.Contains("The limit is 1000000", Assert.Throws<ArgumentException>(() => HealthModelBuildManifest.Parse(tooLong)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1_000, 0, false)]
    [InlineData(1_001, 0, true)]
    [InlineData(500, 501, true)]
    [InlineData(0, 1_001, true)]
    public void Parse_RefusesAManifestThatNamesTooManyResources(int written, int deleted, bool refused)
    {
        var json = new JsonObject
        {
            ["entities"] = new JsonArray([.. Enumerable.Range(0, written).Select(index => (JsonNode)new JsonObject { ["name"] = $"w{index}" })]),
            ["delete"] = new JsonObject { ["relationships"] = new JsonArray([.. Enumerable.Range(0, deleted).Select(index => (JsonNode)$"d{index}")]) },
        }.ToJsonString();

        var parse = () => HealthModelBuildManifest.Parse(json);

        Assert.Equal(refused, Record.Exception(parse)?.Message.Contains("The limit is 1000", StringComparison.Ordinal) ?? false);
    }

    [Fact]
    public void Parse_NamesAtMostEightMistakes()
    {
        var json = new JsonObject { ["entities"] = new JsonArray([.. Enumerable.Range(0, 10).Select(_ => (JsonNode)new JsonObject())]) }.ToJsonString();

        var message = Assert.Throws<ArgumentException>(() => HealthModelBuildManifest.Parse(json)).Message;

        Assert.Equal(8, message.Split("must be an object with a name").Length - 1);
        Assert.EndsWith("(2 more)", message, StringComparison.Ordinal);
    }
}
