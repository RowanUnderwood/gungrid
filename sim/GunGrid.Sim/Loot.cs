namespace GunGrid.Sim;

/// <summary>
/// The shared drop pool. Item N is the same for every team, so luck changes what combinations a match
/// offers but never which side gets them. Passives come from a bag holding one of each, so both sides
/// reach a Detector within the same bag that contains a Phase Cloak.
/// </summary>
public sealed class DropPool(ulong seed)
{
    static readonly ModuleKind[] Pattern =
    [
        ModuleKind.Weapon, ModuleKind.Passive, ModuleKind.Connector, ModuleKind.Passive, ModuleKind.Weapon,
        ModuleKind.Passive, ModuleKind.Connector, ModuleKind.Passive, ModuleKind.Weapon, ModuleKind.Body,
    ];

    public sealed record Entry(ModuleDef Def, ulong PortSeed);

    readonly Rng _rng = new(seed);
    readonly List<Entry> _items = [];
    readonly Dictionary<ModuleKind, Queue<ModuleDef>> _bags = [];

    public Entry At(int index)
    {
        while (_items.Count <= index)
        {
            var kinds = Pattern.ToList();
            _rng.Shuffle(kinds);
            foreach (var k in kinds) _items.Add(new(Draw(k), _rng.NextULong()));
        }
        return _items[index];
    }

    ModuleDef Draw(ModuleKind kind)
    {
        if (!_bags.TryGetValue(kind, out var bag)) _bags[kind] = bag = new();
        if (bag.Count == 0)
        {
            var defs = ModuleDb.All.Where(m => m.Kind == kind && m.Drop).ToList();
            _rng.Shuffle(defs);
            foreach (var d in defs) bag.Enqueue(d);
        }
        return bag.Dequeue();
    }
}
