using System.Numerics;

namespace GunGrid.Sim;

public enum Kind { Unit, Hero, Worker, Base, Depot, Factory, Turret, Resource, Chest, Shop, Item }
public enum OrderType { Idle, Move, AttackMove, Attack, Hold, Gather, Build, Pickup, OpenChest, Sneak }

public sealed class Order
{
    public OrderType Type;
    public Vector2 Pos;
    public int Target;
    public string Build = "";
    public int DesignId;
    /// <summary>Chosen by the worker itself, so it may change its mind.</summary>
    public bool Auto;
    /// <summary>Speed of the slowest unit in the group, so that all arrive together. 0: no limit.</summary>
    public float Pace;
    /// <summary>Sneak only: at the destination, waiting with weapons silent for the next order.</summary>
    public bool Arrived;
}

public sealed class Entity
{
    public int Id;
    public int Team;
    public Kind Kind;
    public Vector2 Pos, PrevPos, Vel;
    public float Facing, PrevFacing, Radius = 0.4f;
    public float Hp, MaxHp, Shield, MaxShield, Speed, TurnRate, Sight = 8, DamageMul = 1;
    public BodyType Body;
    public Design? Design;
    public Mount[] Mounts = [];
    internal Mount[] FreeMounts = [], LockedMounts = [];
    /// <summary>Siege Anchor: LockProgress runs from 0 (free) to 1 (locked). The unit cannot move unless it is 0.</summary>
    public bool CanLock, LockWanted; public float LockProgress;
    public bool Locked => LockProgress >= 1;
    public float[] Cooldowns = [];
    public int Cap;

    public Order Order = new();
    public readonly List<Order> Queue = [];
    public Vector2 Home;            // guards return here
    public int TargetId, AimDir = -1;
    internal Vector2 Waypoint;
    internal readonly List<int> Nearby = [];
    internal int HitByTeam = -1, HitByDesign, HitByPlan;
    public int LastHitTick = -1000, LastShotTick = -1000, LastMoveTick;
    public float SlowUntil, Slow, DotLeft, DotRate;
    internal float StuckTime;

    public bool Stealth, IsCopy;
    /// <summary>Sees onto higher ground from below. Flyers do so anyway, and any unit on a ramp.</summary>
    public bool SeesUp;
    public float DetectRange, ReplicateSeconds, ReplicateTimer;
    /// <summary>Bit per side that currently detects this cloaked unit.</summary>
    public int DetectedBy;

    // Medic and Time Bubble. They work by themselves until the charge is used up, and start again at a quarter of it.
    public float HealMax, HealCharge, BubbleMax, BubbleCharge, BubbleRadius;
    public bool BubbleOn;
    /// <summary>Whom this unit heals at the moment, or 0. Its guns are silent meanwhile.</summary>
    public int PatientId;
    internal bool HealWait, BubbleWait; internal int LeaderId, BubbleSeen, HealedBy, HealedTick = -1000;
    /// <summary>Empty: waits for a quarter of the charge.</summary>
    public bool HealWaits => HealWait; public bool BubbleWaits => BubbleWait;
    /// <summary>In an enemy's bubble this tick.</summary>
    public bool Bubbled;
    public bool Support => HealMax > 0 || BubbleMax > 0;
    /// <summary>A support unit without guns. It keeps behind the armed units instead of leading.</summary>
    public bool Aide => Support && Mounts.Length == 0 && Kind == Kind.Unit;

    // Workers
    public int Cargo; public bool CargoSilicon; public float WorkTimer; public int ResourceId;
    /// <summary>The base or depot this worker gathers around. 0: choose the nearest.</summary>
    public int SiteId;
    // Resources
    public bool IsSilicon; public int Amount;
    // Buildings
    public int Footprint, Tier; public float BuildLeft, BuildTotal;
    public bool Done => BuildLeft <= 0;
    public readonly List<int> Production = []; // design ids; 0 is a worker, -1 the hero
    public float UpgradeLeft, UpgradeTotal;
    public float Progress; public Vector2? Rally;
    /// <summary>Factories: control group for new units, 0 for none. Group 1 is the main army.</summary>
    public int AutoGroup = 1;
    // Loot
    public Module? Item; public readonly List<Module> Carried = [];
    public Offer?[] Offers = [];
    /// <summary>Control group the unit should join when it leaves the factory.</summary>
    public int BornGroup;
    /// <summary>Control groups the unit is in, bit n for group n. Members near each other help each other.</summary>
    public int Groups;
    /// <summary>The enemy this idle unit answers or was called against, the area it must stay in to be worth it, and how far from its post the unit may go.</summary>
    internal int RousedBy; internal Vector2 RousedAt; internal float RousedReach, RousedLeash;
    // Workers running from danger. Their order waits meanwhile.
    internal int FleeUntil, CalmUntil; internal Vector2 FleeTo;
    public bool Flees(int tick) => tick < FleeUntil;

    public bool Alive => Hp > 0;
    public bool IsBuilding => Footprint > 0;
    public bool Mobile => Kind is Kind.Unit or Kind.Hero or Kind.Worker;
    public bool Targetable => Kind is Kind.Unit or Kind.Hero or Kind.Worker or Kind.Base or Kind.Depot or Kind.Factory or Kind.Turret;
    public bool Cloaked(int tick) => Stealth && tick - LastShotTick > 60 && tick - LastHitTick > 30;
}

public sealed record Offer(Module Module, int Carbon, int Silicon);

public enum ModuleState { Pool, Used }

public sealed class Owned(Module module)
{
    public Module Module { get; } = module;
    public ModuleState State;
    public int DesignId;      // when used; the hero's loadout is -1
}

public sealed class Team
{
    public int Index, Side;
    /// <summary>Number of its base among those of the map.</summary>
    public int Start;
    /// <summary>GaveUp: the AI plays on for the player while a human team mate has not. Out: beaten.</summary>
    public bool Human, GaveUp, Out; public int OutTick;
    public int Carbon, Silicon, CapUsed, CapMax;
    public readonly SortedDictionary<int, Owned> Modules = [];
    public readonly SortedDictionary<int, Design> Designs = [];
    public Design HeroDesign = null!;
    public int HeroId, BaseId, HeroDeaths, LootCursor;
    public float HeroHp, HeroSpeed, HeroDamage;
    public Offer?[] Shop = new Offer?[4];
    public bool[] Visible = [], Explored = [];
    // Statistics for playtesting
    public int Tier2Tick, Tier3Tick;
    public readonly SortedDictionary<int, Tally> Tallies = [];
    /// <summary>Every version of every design and hero loadout saved in this match, also those replaced or dismantled since.</summary>
    public readonly List<Plan> Plans = [];
    internal int SneakWarnTick = -1000;
    /// <summary>The latest quick message.</summary>
    public (Signal what, Vector2 at, int tick) Said = (Signal.Yes, default, -1000);
    internal int HeroGroups = 1 << 1;
    public int UnitsBuilt, UnitsLost, ModulesFound, ChestsOpened, Gathered;
    public float DamageDealt;
    /// <summary>How many units containing each module were built.</summary>
    public readonly SortedDictionary<string, int> Fielded = new(StringComparer.Ordinal);
}

public sealed class Projectile
{
    public Vector2 Pos, Prev, Vel, Goal;
    public float Life, Damage, Splash, Homing, Slow, Dot;
    public int Team, Source, DesignId, Plan, Chain, Pierce, FromHeight;
    public DamageType Type;
    public bool Lob, IgnoreShield, Crit;
    /// <summary>In an enemy's bubble: slow, and weaker if it hits there.</summary>
    public bool Bubbled;
    public float LobTotal;
    /// <summary>For drawing only: where the shot began, how far away its target was, and whether that was a flyer.</summary>
    public Vector2 From; public float AimDistance; public bool ToAir;
    public bool FromAir => FromHeight > 5;
    public readonly int[] Hits = new int[8];
    public int HitCount;
}

/// <summary>One saved version of a design, and what the units built from exactly this version achieved.</summary>
public sealed record Plan(Design Design, int Tick, Tally Tally);

/// <summary>What one design achieved. Id -1 is the hero, 0 is anything without a design.</summary>
public sealed class Tally
{
    public string Name = "";
    public int Built, Lost, Kills, Cost;
    public float Damage, Healed;
    /// <summary>Resource value of what it destroyed.</summary>
    public int KillValue;
}
