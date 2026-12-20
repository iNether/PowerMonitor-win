// SPDX-License-Identifier: GPL-2.0-or-later
// The models Settings offers in place of the detected one: those of the same brand
// with a known battery size.

using Bluetti.Core.Brands;

namespace Bluetti.Core;

public static class ModelCatalog
{
    /// <summary>The brand's models with a usual battery size, in name order.</summary>
    public static IReadOnlyList<string> For(Brand brand)
    {
        IEnumerable<string> models = brand == Brand.Bluetti
            ? Reading.CapacityWh.Keys.Concat(Reading.PackModels)
            : Drivers.All.Where(d => d.Brand == brand).SelectMany(d => d.Capacities.Keys);
        return models.Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
