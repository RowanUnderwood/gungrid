using System.Numerics;
using GunGrid.Sim;

/// <summary>
/// Armies of equal cost attack each other on the flat test map: guns only against guns with support. Each pair is fought
/// from both sides. Units that cannot be paid in full are left out, and the other side gets no more than the same sum.
/// </summary>
static class Support
{
    static Placement P(string id, int x, int y, int rot = 0) { var d = ModuleDb.Get(id); return new(d.Kind == ModuleKind.Connector ? new Module(0, d, d.Edges) : Module.Create(0, d, new Rng(1)), x, y, rot); }

    /// <summary>A usual mid-game unit: three guns on a strut, a passive, and optionally one more module.</summary>
    static Design Fighter(string body, string gun, string? extra = null)
    {
        var parts = new List<Placement> { P(body, 1, 3), P("con_i3", 0, 2), P(gun, 0, 1), P(gun, 1, 1), P(gun, 2, 1), P("pas_rate", 3, 2) };
        if (extra != null) parts.Add(P(extra, 0, 3));
        return new(6, parts, "Fighter") { Id = 1 };
    }
    static Design Aide(string body, string passive, int count)
    {
        var at = new[] { (1, 1), (0, 2), (2, 2), (1, 3) };
        return new(4, [P(body, 1, 2), .. Enumerable.Range(0, count).Select(i => P(passive, at[i].Item1, at[i].Item2))], "Aide") { Id = 2 };
    }
    static int Cost(Design d) => d.Stats.Carbon + d.Stats.Silicon;

    sealed class Count { public int Won, Lost, Fights, Long, LongEmpty, Short, ShortEmpty; public float Seconds, Left; }

    /// <summary>Armies as lists of designs; a budget in fighters without support.</summary>
    static List<Design> Army(string kind, string body, string gun, string module, int size)
    {
        var plain = Fighter(body, gun); int money = Cost(plain) * size;
        var list = new List<Design>();
        if (kind == "every") { var d = Fighter(body, gun, module); while (money >= Cost(d)) { list.Add(d); money -= Cost(d); } return list; }
        if (kind.StartsWith("aide")) { var a = Aide(body, module, kind[^1] - '0'); for (int i = 0; i < size / 5; i++) { list.Add(a); money -= Cost(a); } }
        while (money >= Cost(plain)) { list.Add(plain); money -= Cost(plain); }
        return list;
    }

    static void Fight(List<Design> a, List<Design> b, bool swap, ulong seed, Count k, float tough = 1)
    {
        var w = new World(new() { Seed = seed, Arena = true });
        int own = swap ? 1 : 0;
        List<Entity> Place(List<Design> army, int team)
        {
            float x = team == 0 ? 7 : 29; int sign = team == 0 ? -1 : 1, n = 0;
            var rng = new Rng(seed * 31 + (ulong)team);
            return [.. army.OrderBy(d => d.Stats.Mounts.Length == 0 ? 1 : 0).Select(d => { int i = n++; return w.SpawnUnit(team, d, new(x + sign * (i / 5) * 1.5f + rng.Range(-0.2f, 0.2f), 18 + (i % 5 - 2) * 1.5f + rng.Range(-0.2f, 0.2f)), team == 0 ? 0 : MathF.PI); })];
        }
        // Tougher units make a long fight out of the same armies.
        var mine = Place(a, own); var theirs = Place(b, 1 - own);
        foreach (var (army, team) in new[] { (mine, own), (theirs, 1 - own) }) w.Submit(new() { Type = CommandType.AttackMove, Team = team, Units = [.. army.Select(e => e.Id)], X = team == 0 ? 29 : 7, Y = 18 });
        foreach (var e in mine.Concat(theirs)) { e.MaxHp *= tough; e.Hp = e.MaxHp; }
        bool Fights(List<Entity> l) => l.Any(e => e.Alive && e.Mounts.Length > 0);
        int first = -1; bool empty = false;
        while (w.Seconds < 180 && Fights(mine) && Fights(theirs))
        {
            w.Step();
            if (first < 0 && w.Events.Any(e => e.Type == EventType.Hit)) first = w.Tick;
            empty |= mine.Any(e => e.Alive && e.Support && (e.HealMax <= 0 || e.HealCharge <= 1) && (e.BubbleMax <= 0 || e.BubbleCharge <= 0.05f));
        }
        float took = (w.Tick - first) * World.Dt;
        k.Fights++; k.Seconds += took;
        if (Fights(mine) && !Fights(theirs)) k.Won++; else if (!Fights(mine) && Fights(theirs)) k.Lost++;
        k.Left += mine.Where(e => e.Alive).Sum(e => (float)Cost(e.Design!)) / mine.Sum(e => Cost(e.Design!));
        if (took >= 30) { k.Long++; if (empty) k.LongEmpty++; } else if (took < 10) { k.Short++; if (empty) k.ShortEmpty++; }
    }

    public static void Run(int seeds, string only = "pas_")
    {
        string[] guns = ["wpn_cannon", "wpn_flame", "wpn_ap", "wpn_acid", "wpn_arty"];
        foreach (string module in new[] { "pas_medic", "pas_bubble" }.Where(m => m.Contains(only)))
            foreach (string kind in new[] { "aide1", "aide2", "every" })
            {
                var all = new Count(); var by = new SortedDictionary<string, Count>(StringComparer.Ordinal);
                foreach (string body in new[] { "body_walk", "body_drive" })
                    foreach (string gun in guns)
                        foreach (int size in new[] { 5, 10, 20 })
                            for (ulong s = 1; s <= (ulong)seeds; s++)
                            {
                                var plain = Army("plain", body, gun, module, size); var with = Army(kind, body, gun, module, size);
                                foreach (bool swap in new[] { false, true })
                                    {
                                        int won = all.Won, lost = all.Lost;
                                        Fight(with, plain, swap, s, all);
                                        foreach (var key in new[] { gun, $"size {size:00}", body })
                                        {
                                            if (!by.TryGetValue(key, out var c)) by[key] = c = new();
                                            c.Won += all.Won - won; c.Lost += all.Lost - lost;
                                        }
                                    }
                            }
                var longer = new Count();
                foreach (string gun in guns) for (ulong s = 1; s <= (ulong)seeds; s++) foreach (bool swap in new[] { false, true }) Fight(Army(kind, "body_walk", gun, module, 10), Army("plain", "body_walk", gun, module, 10), swap, s, longer, 8);
                static string Share(int a, int n) => n == 0 ? "-" : $"{100f * a / n:0}%";
                Console.WriteLine($"{module} {kind}: won {Share(all.Won, all.Won + all.Lost)} of {all.Fights}, {all.Seconds / all.Fights:0} s, left {100 * all.Left / all.Fights:0}%; ran out in {Share(all.LongEmpty, all.Long)} of {all.Long} long fights, {Share(all.ShortEmpty, all.Short)} of {all.Short} short ones");
                Console.WriteLine($"   units with 8 times the health: won {Share(longer.Won, longer.Won + longer.Lost)}, {longer.Seconds / longer.Fights:0} s; ran out in {Share(longer.LongEmpty, longer.Long)} of {longer.Long} long fights");
                Console.WriteLine("   " + string.Join("  ", by.Select(c => $"{c.Key.Replace("wpn_", "").Replace("body_", "")} {Share(c.Value.Won, c.Value.Won + c.Value.Lost)}")));
            }
    }
}
