// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json.Nodes;
using Azure.Mcp.Core.Services.Azure;
using Azure.Mcp.Tools.Monitor.Models.HealthModels;
using Azure.ResourceManager.CloudHealth;

namespace Azure.Mcp.Tools.Monitor.Services;

internal sealed class MonitorHealthModelBuildService(IAzureService azureService)
    : BaseAzureService(azureService), IMonitorHealthModelBuildService
{
    public async Task<HealthModelBuildResult> BuildHealthModel(
        string subscription,
        string resourceGroup,
        string healthModel,
        string manifest,
        string? tenant = null,
        CancellationToken cancellationToken = default)
    {
        ValidateRequiredParameters(
            (nameof(subscription), subscription),
            (nameof(resourceGroup), resourceGroup),
            (nameof(healthModel), healthModel),
            (nameof(manifest), manifest));
        if (!HealthModelBuildManifest.IsSinglePathSegment(resourceGroup))
        {
            throw new ArgumentException("Resource group must be a single non-empty ARM path segment.", nameof(resourceGroup));
        }

        if (!HealthModelBuildManifest.IsSinglePathSegment(healthModel))
        {
            throw new ArgumentException("Health model must be a single non-empty ARM path segment.", nameof(healthModel));
        }

        var parsed = HealthModelBuildManifest.Parse(manifest);
        var subscriptionId = await MonitorHealthModelService.ResolveSubscriptionId(AzureService, subscription, tenant, cancellationToken);
        var armClient = await CreateArmClientAsync(tenant, HealthModelApi.ClientOptions(), cancellationToken);
        var client = new HealthModelBuildClient(AzureService, armClient, HealthModelResource.CreateResourceIdentifier(subscriptionId, resourceGroup, healthModel));
        return await RunAsync(client, parsed, healthModel, cancellationToken);
    }

    internal static async Task<HealthModelBuildResult> RunAsync(IHealthModelBuildClient client, HealthModelBuildManifest manifest, string healthModel, CancellationToken cancellationToken)
    {
        if (!await client.HealthModelExistsAsync(cancellationToken))
        {
            throw new ArgumentException($"Health model '{healthModel}' must already exist before monitor healthmodels build can run. The command never creates or updates the parent health model. Create the model separately, then rerun the build.");
        }

        var live = await ReadAsync(client, manifest, cancellationToken);
        return await HealthModelBuildExecutor.RunAsync(
            HealthModelBuildPlanner.Plan(manifest, live), client, MonitorHealthModelService.MaxConcurrentRequests, cancellationToken);
    }

    private static async Task<Dictionary<string, JsonObject>> ReadAsync(IHealthModelBuildClient client, HealthModelBuildManifest manifest, CancellationToken cancellationToken)
    {
        var live = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var named = manifest.Writes.Select(write => (write.Kind, write.Name)).Concat(manifest.Deletes).ToList();
        var found = new JsonObject?[named.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, named.Count),
            new ParallelOptions { MaxDegreeOfParallelism = MonitorHealthModelService.MaxConcurrentRequests, CancellationToken = cancellationToken },
            async (index, token) => found[index] = await client.GetAsync(named[index].Kind, named[index].Name, token));
        for (var index = 0; index < named.Count; index++)
        {
            if (found[index] is { } resource)
            {
                live[HealthModelBuildManifest.Key(named[index].Kind, named[index].Name)] = resource;
            }
        }

        return live;
    }
}
