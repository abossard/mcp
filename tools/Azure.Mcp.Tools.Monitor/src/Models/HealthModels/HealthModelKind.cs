// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace Azure.Mcp.Tools.Monitor.Models.HealthModels;

/// <summary>Identifies child resource kinds. The enum order defines the write order and the reverse delete order.</summary>
internal enum HealthModelKind
{
    AuthenticationSettings,
    SignalDefinitions,
    Entities,
    DiscoveryRules,
    Relationships,
}
