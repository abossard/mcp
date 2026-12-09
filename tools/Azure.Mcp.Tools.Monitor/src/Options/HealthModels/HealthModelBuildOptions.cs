// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Azure.Mcp.Core.Options;
using Microsoft.Mcp.Core.Options;

namespace Azure.Mcp.Tools.Monitor.Options.HealthModels;

public sealed class HealthModelBuildOptions : ISubscriptionOption
{
    [Option(Description = "Specify the name of the existing parent health model whose sub-resources should be built. The command never creates or updates the parent.")]
    public required string HealthModel { get; set; }

    [Option(Description = OptionDescriptions.ResourceGroup)]
    public required string ResourceGroup { get; set; }

    [Option(Description = "Provide one JSON object for sub-resources of the existing parent health model. Use the CloudHealth API object shapes that 'inspect' returns. Every section is optional. "
        + "Set authenticationSettings, signalDefinitions, entities, relationships, and discoveryRules to arrays of {name, properties}. "
        + "The model and healthModel sections are unsupported. Set 'delete' to {<section>: [names]} to delete child resources. The command cannot create, update, or delete the parent health model. "
        + "The command merges a resource with the live resource that has the same name. A null value removes a property. An array replaces the live array. To remove a signal, omit it from the entity's complete signals array. "
        + "Example: {\"entities\":[{\"name\":\"web\",\"properties\":{\"displayName\":\"Web\"}}],\"delete\":{\"relationships\":[\"old\"]}}")]
    public required string Manifest { get; set; }

    [Option(Description = OptionDescriptions.Tenant)]
    public string? Tenant { get; set; }

    [Option(Description = OptionDescriptions.Subscription)]
    public string? Subscription { get; set; }
}
