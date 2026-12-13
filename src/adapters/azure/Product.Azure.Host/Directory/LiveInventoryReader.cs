using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Options;
using Product.Mcp.Core.Backend;

namespace Product.Azure.Host;

/// <summary>
/// The live inventory of a Live or Recorded install, behind the MCP core's <see cref="IInventoryReader"/> port (wave 11):
/// each estate goes to its own reader. Microsoft's agent registry (<see cref="DirectoryOptions.AgentRegistryEstate"/>) is
/// read by <see cref="AgentRegistryReader"/> on Microsoft Graph, and every other estate by
/// <see cref="PowerPlatformInventoryReader"/> on the Power Platform API. The estates this server reads are those
/// <see cref="DirectoryOptions.InventoryEstateKeys"/> names, by default the Power Platform inventory alone, so a gap check
/// run that names no estates reads the registry only once an operator turns it on.
/// </summary>
public sealed class LiveInventoryReader : IInventoryReader
{
    private readonly PowerPlatformInventoryReader _platform;
    private readonly AgentRegistryReader _registry;
    private readonly IOptions<DirectoryOptions> _options;

    /// <summary>Creates the reader.</summary>
    public LiveInventoryReader(PowerPlatformInventoryReader platform, AgentRegistryReader registry, IOptions<DirectoryOptions> options)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <inheritdoc />
    public bool ReadsEstate(string estateKey)
    {
        return _options.Value.EffectiveInventoryEstateKeys.Contains(estateKey, StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public DirectoryAnswer<InventoryPage> Query(BackendCaller asAdmin, string estateKey, IReadOnlyList<string>? environmentIds, string? skipToken)
    {
        return string.Equals(estateKey, DirectoryOptions.AgentRegistryEstate, StringComparison.Ordinal)
            ? _registry.Query(asAdmin, estateKey, environmentIds, skipToken)
            : _platform.Query(asAdmin, estateKey, environmentIds, skipToken);
    }
}
