using GunGrid.Sim;

namespace GunGrid.Net;

public enum SeatKind { Open, Human, Ai, Closed }

/// <summary>One place in a match. Id tells people apart: 0 is the host.</summary>
public sealed record Seat(SeatKind Kind = SeatKind.Open, int Side = 0, int Colour = 0, float Damage = 1, string? Name = null, string? Platform = null, bool Ready = false, int Id = 0);

/// <summary>The lobby as it travels.</summary>
public sealed record LobbyState(string Map, Seat[] Seats);

/// <summary>A player of a match that begins. Platform is empty for the AI.</summary>
public sealed record MatchPlayer(string Name, string Platform, int Side, int Colour, float Damage, bool Human);

/// <summary>What everybody needs to begin the same match. You: the player this computer has.</summary>
public sealed record MatchStart(ulong Seed, DateTime When, string Connection, string Map, MatchPlayer[] Players, int You)
{
    public WorldOptions Options() => new() { Seed = Seed, Map = Map, Players = [.. Players.Select(p => new PlayerSetup(p.Side, p.Damage, p.Human))] };
}

/// <summary>Who plays, on which side and with what handicap. The host's is the one that counts; it also serves matches against the AI alone.</summary>
public sealed class Lobby
{
    public enum Preset { Duel, Teams, FreeForAll, AgainstAi }

    public static readonly string[] Colours = ["Cyan", "Red", "Yellow", "Green", "Blue", "White", "Grey", "Brown"];
    public static readonly float[] Damages = [1, 1.25f, 1.5f, 2];
    public static int Room(string map) => map == Sim.Map.Small ? 2 : map == Sim.Map.Load ? 8 : 4;

    /// <summary>Nobody can join: seats are filled by the AI or closed.</summary>
    public readonly bool Solo;
    public string Map { get; private set; } = Sim.Map.Small;
    public Seat[] Seats { get; private set; } = [];
    int ColourCount => Math.Max(4, Seats.Length);

    public Lobby(Player host, bool solo = false)
    {
        Solo = solo;
        Seats = [new(SeatKind.Human, Name: host.Name, Platform: host.Platform)];
        Use(Preset.Duel);
    }

    Lobby(LobbyState s) { Map = s.Map; Seats = s.Seats; }

    public LobbyState State => new(Map, Seats);
    /// <summary>A guest's copy. Null when the host sent nonsense.</summary>
    public static Lobby? From(LobbyState? s, Func<string?, int, string> clean)
    {
        if (s is not { Seats: { Length: >= 2 and <= World.MaxPlayers } seats, Map: not null } || !Known(s.Map)) return null;
        if (seats.Any(p => p == null || !Enum.IsDefined(p.Kind) || !Fits(p.Side, p.Colour, p.Damage))) return null;
        return new(s with { Seats = [.. seats.Select(p => p with { Name = p.Name == null ? null : clean(p.Name, 12), Platform = p.Platform == null ? null : clean(p.Platform, 30) })] });
    }

    static bool Known(string map) => Sim.Map.Names.Contains(map) || map == Sim.Map.Load;
    static bool Fits(int side, int colour, float damage) => side is >= 0 and < World.MaxPlayers && colour >= 0 && colour < Colours.Length && Damages.Contains(damage);

    /// <summary>Whether a match from the host can be played here.</summary>
    public static bool Valid(MatchStart m) => m.Map != null && Known(m.Map) && m.Players is { Length: >= 2 } p && p.Length <= Room(m.Map) && m.You >= 0 && m.You < p.Length
        && p.All(x => x is { Name: not null } && Fits(x.Side, x.Colour, x.Damage)) && p.Select(x => x.Side).Distinct().Count() > 1;

    public int SeatOf(int id) => Array.FindIndex(Seats, s => s.Kind == SeatKind.Human && s.Id == id);
    public int Humans => Seats.Count(s => s.Kind == SeatKind.Human);
    public int Taken => Seats.Count(s => s.Kind is SeatKind.Human or SeatKind.Ai);

    // ---------------------------------------------------------------- the host's changes

    void Unready() { for (int i = 0; i < Seats.Length; i++) Seats[i] = Seats[i] with { Ready = false }; }

    bool Fits(Preset p) => p switch { Preset.Duel => Humans <= 2, Preset.AgainstAi => Humans <= 3, _ => true };
    public bool Can(Preset p) => Fits(p);

    /// <summary>Sets every seat at once. People stay, in the order they have.</summary>
    public void Use(Preset p)
    {
        if (!Fits(p)) return;
        var people = Seats.Where(s => s.Kind == SeatKind.Human).ToList();
        Map = p == Preset.Duel ? Sim.Map.Small : Sim.Map.Large;
        // Against the AI: two people against two AIs, or as many as there are people if those are more.
        int friends = p == Preset.AgainstAi ? Math.Max(Solo ? 1 : 2, people.Count) : 0;
        Seats = [.. Enumerable.Range(0, Room(Map)).Select(i =>
        {
            int side = p switch { Preset.Teams => i / 2, Preset.AgainstAi => i < friends ? 0 : 1, _ => i };
            var kind = p == Preset.AgainstAi && i >= friends || Solo ? SeatKind.Ai : SeatKind.Open;
            return i < people.Count ? people[i] with { Side = side, Colour = i, Damage = 1 } : new Seat(kind, side, i);
        })];
        Unready();
    }

    /// <summary>The other map. The small one has two seats, so it needs at most two people.</summary>
    public void SetMap(string map)
    {
        if (map == Map || !Known(map) || Humans > Room(map)) return;
        var keep = Seats.Where(s => s.Kind == SeatKind.Human).Concat(Seats.Where(s => s.Kind != SeatKind.Human)).Take(Room(map)).ToList();
        Map = map; Seats = [.. keep];
        while (Seats.Length < Room(map)) Seats = [.. Seats, new(Solo ? SeatKind.Ai : SeatKind.Open)];
        for (int i = 0; i < Seats.Length; i++) Seats[i] = Seats[i] with { Side = i, Colour = i };
        Unready();
    }

    /// <summary>Open, AI, closed and round again. Not for a person; see Remove.</summary>
    public void NextKind(int seat)
    {
        if (Seats[seat].Kind == SeatKind.Human) return;
        Seats[seat] = Seats[seat] with { Kind = Seats[seat].Kind switch { SeatKind.Open => SeatKind.Ai, SeatKind.Ai => SeatKind.Closed, _ => Solo ? SeatKind.Ai : SeatKind.Open } };
        Unready();
    }

    public void NextSide(int seat) { Seats[seat] = Seats[seat] with { Side = (Seats[seat].Side + 1) % Seats.Length }; Unready(); }
    public void NextDamage(int seat) { Seats[seat] = Seats[seat] with { Damage = Damages[(Array.IndexOf(Damages, Seats[seat].Damage) + 1) % Damages.Length] }; Unready(); }

    /// <summary>The next colour. Whoever had it gets this one's. Only the host may take one from another person.</summary>
    public void NextColour(int seat, bool host)
    {
        int old = Seats[seat].Colour;
        for (int k = 1; k < ColourCount; k++)
        {
            int c = (old + k) % ColourCount, holder = Array.FindIndex(Seats, s => s.Colour == c);
            if (holder >= 0 && Seats[holder].Kind == SeatKind.Human && !host) continue;
            if (holder >= 0) Seats[holder] = Seats[holder] with { Colour = old };
            Seats[seat] = Seats[seat] with { Colour = c };
            return;
        }
    }

    /// <summary>Seats a guest. False when there is no open seat.</summary>
    public bool Add(Player p, int id)
    {
        int at = Array.FindIndex(Seats, s => s.Kind == SeatKind.Open);
        if (at < 0) return false;
        Seats[at] = Seats[at] with { Kind = SeatKind.Human, Name = p.Name, Platform = p.Platform, Id = id };
        Unready();
        return true;
    }

    /// <summary>Opens the seat of somebody who left.</summary>
    public void Remove(int id)
    {
        if (SeatOf(id) is >= 0 and var at) Seats[at] = new(SeatKind.Open, Seats[at].Side, Seats[at].Colour);
        Unready();
    }

    public void SetReady(int id, bool on) { if (SeatOf(id) is >= 0 and var at) Seats[at] = Seats[at] with { Ready = on }; }
    /// <summary>The host has changed their name since.</summary>
    public void Rename(Player host) { if (SeatOf(0) is >= 0 and var at) Seats[at] = Seats[at] with { Name = host.Name, Platform = host.Platform }; }
    public void NoneReady() => Unready();

    /// <summary>Why a match cannot begin yet, or null.</summary>
    public string? Missing => Seats.Any(s => s.Kind == SeatKind.Open) ? "Waiting for players. Open seats can also go to the AI or be closed."
        : Taken < 2 ? "A match needs two players" : Seats.Where(s => s.Kind is SeatKind.Human or SeatKind.Ai).Select(s => s.Side).Distinct().Count() < 2 ? "Everybody is on the same side" : null;
    public bool AllReady => Missing == null && Seats.All(s => s.Kind != SeatKind.Human || s.Ready);

    /// <summary>The match as set up, with a different name for everybody. Players are numbered by seat; see PlayerOf.</summary>
    public MatchStart Make(ulong seed, DateTime when, string connection)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string Name(string wish)
        {
            if (Seats.Count(s => s.Kind == SeatKind.Human && string.Equals(s.Name, wish, StringComparison.OrdinalIgnoreCase)) < 2 && used.Add(wish)) return wish;
            for (int i = 1; ; i++) if (used.Add($"{wish} {i}")) return $"{wish} {i}";
        }
        var on = Seats.Where(s => s.Kind is SeatKind.Human or SeatKind.Ai).ToList();
        var people = on.Select(s => s.Kind == SeatKind.Human ? Name(s.Name ?? "Player") : null).ToList(); // people choose first
        return new(seed, when, connection, Map, [.. on.Select((s, i) => new MatchPlayer(people[i] ?? Name(on.Count == 2 ? "AI" : Colours[s.Colour] + " AI"), s.Platform ?? "", s.Side, s.Colour, s.Damage, s.Kind == SeatKind.Human))], 0);
    }

    /// <summary>The number in the match of the person with this id.</summary>
    public int PlayerOf(int id) => Seats.Take(SeatOf(id)).Count(s => s.Kind is SeatKind.Human or SeatKind.Ai);
}
