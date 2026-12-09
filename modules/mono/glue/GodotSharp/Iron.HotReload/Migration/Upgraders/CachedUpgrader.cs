// Portions Copyright (c) 2025 Facepunch Studios Ltd. MIT License.
// Derived from Facepunch/sbox-public engine/Sandbox.Hotload/Upgraders/CachedUpgrader.cs @ d8a8c6ce.
// Adapted for Iron Engine: one reference-keyed table that outlives the migration (hosts read it after the commit).

namespace Iron.HotReload;

[UpgraderGroup(typeof(ReferenceTypeUpgraderGroup), GroupOrder.First)]
public class CachedUpgrader : Hotload.InstanceUpgrader
{
    private readonly Dictionary<object, object> _replaced = new(ReferenceEqualityComparer.Instance);

    /// <summary>Every candidate created so far, by the object it replaces.</summary>
    public IReadOnlyDictionary<object, object> Replacements => _replaced;

    public bool TryGetCachedInstance(object inst, out object? cached) => _replaced.TryGetValue(inst, out cached);

    public new void AddCachedInstance(object inst, object cached) => _replaced[inst] = cached;

    public override bool ShouldProcessType(Type type) => !type.IsValueType;

    protected override bool OnTryCreateNewInstance(object oldInstance, out object? newInstance) => TryGetCachedInstance(oldInstance, out newInstance);

    protected override bool OnTryUpgradeInstance(object oldInstance, object newInstance, bool createdElsewhere) => false;
}
