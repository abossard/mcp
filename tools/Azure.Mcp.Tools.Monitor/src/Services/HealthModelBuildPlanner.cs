// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Mcp.Tools.Monitor.Models.HealthModels;

namespace Azure.Mcp.Tools.Monitor.Services;

/// <summary>Creates a build plan from the manifest and the named live resources. The planner does not perform I/O.</summary>
internal static class HealthModelBuildPlanner
{
    // The output from inspect can contain fields that the service sets. These fields do not describe a change.
    private static readonly string[] s_envelope = ["name", "id", "type", "systemData", "etag"];
    private static readonly HashSet<string> s_serviceOwned = new(StringComparer.Ordinal) { "provisioningState", "healthState", "status", "discoveredBy", "entityName", "error", "principalId", "tenantId", "clientId" };

    internal static List<HealthModelBuildStep> Plan(HealthModelBuildManifest manifest, IReadOnlyDictionary<string, JsonObject> live)
    {
        var mistakes = new List<string>();
        var steps = manifest.Writes.Select(write => PlanWrite(write.Kind, write.Name, write.Body, live, mistakes)).ToList();
        steps.AddRange(manifest.Deletes.Select(delete => new HealthModelBuildStep(
            delete.Kind,
            delete.Name,
            live.ContainsKey(HealthModelBuildManifest.Key(delete.Kind, delete.Name)) ? HealthModelBuildAction.Deleted : HealthModelBuildAction.Unchanged)));
        return mistakes.Count > 0 ? throw HealthModelBuildManifest.Invalid(mistakes) : steps;
    }

    private static HealthModelBuildStep PlanWrite(HealthModelKind kind, string name, JsonObject body, IReadOnlyDictionary<string, JsonObject> live, List<string> mistakes)
    {
        var key = HealthModelBuildManifest.Key(kind, name);
        var current = live.GetValueOrDefault(key);
        try
        {
            var after = HealthModelWire.Writable(kind, HealthModelJson.Merge(current, body));
            var before = current is null ? null : HealthModelWire.Writable(kind, current);
            RemoveIntroducedEmptyTags(before, after);

            var kept = HealthModelJson.Paths(after, includeEmpty: true);
            var returned = HealthModelJson.Paths(current, includeEmpty: true);
            var unknown = HealthModelJson.Paths(body, includeEmpty: true)
                .Where(path => !ContainsPath(kept, path) && !ContainsPath(returned, path) && !ServiceOwned(path) && !IsSupportedTagPath(kind, path))
                .Order(StringComparer.Ordinal)
                .ToList();
            if (unknown.Count > 0)
            {
                var kindOfProperty = unknown.Count == 1 ? "property" : "properties";
                var names = string.Join(", ", unknown.Select(path => $"'{path}'"));
                mistakes.Add($"{key}: CloudHealth API {HealthModelApi.Version} does not support {kindOfProperty} {names}. Correct or remove {(unknown.Count == 1 ? "it" : "them")}.");
            }

            return new(kind, name, before is null ? HealthModelBuildAction.Created : JsonNode.DeepEquals(before, after) ? HealthModelBuildAction.Unchanged : HealthModelBuildAction.Updated, after);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or JsonException or ArgumentException or InvalidCastException or KeyNotFoundException)
        {
            mistakes.Add($"{key} is not a valid object: {ex.Message.Split('\n')[0].Trim()}");
            return new(kind, name, HealthModelBuildAction.Unchanged);
        }
    }

    private static void RemoveIntroducedEmptyTags(JsonObject? before, JsonObject after)
    {
        if (before?["properties"]?["tags"] is not null
            || after["properties"] is not JsonObject properties
            || properties["tags"] is not JsonObject { Count: 0 })
        {
            return;
        }

        properties.Remove("tags");
    }

    private static bool ServiceOwned(string path)
    {
        var segments = path.Split('.');
        return s_envelope.Contains(segments[0]) || segments.Any(s_serviceOwned.Contains);
    }

    private static bool IsSupportedTagPath(HealthModelKind kind, string path)
    {
        if (!path.StartsWith("properties.tags", StringComparison.Ordinal)
            || path.Length > "properties.tags".Length && path["properties.tags".Length] != '.')
        {
            return false;
        }

        const string TagProbe = "mcpTagProbe";
        var probe = new JsonObject
        {
            ["properties"] = new JsonObject { ["tags"] = new JsonObject { [TagProbe] = "value" } },
        };
        try
        {
            return HealthModelJson.Paths(HealthModelWire.Writable(kind, probe)).Contains($"properties.tags.{TagProbe}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or JsonException or ArgumentException or InvalidCastException or KeyNotFoundException)
        {
            return false;
        }
    }

    private static bool ContainsPath(HashSet<string> paths, string path)
    {
        var slash = path.IndexOf('/');
        return paths.Any(kept =>
            kept == path
            || kept.StartsWith(path + '.', StringComparison.Ordinal)
            || (slash > 0
                && kept.IndexOf('/') == slash
                && kept[..slash] == path[..slash]
                && (kept[slash..].Equals(path[slash..], StringComparison.OrdinalIgnoreCase)
                    || kept[slash..].StartsWith(path[slash..] + '.', StringComparison.OrdinalIgnoreCase))));
    }
}
