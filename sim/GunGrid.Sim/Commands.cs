using System.Numerics;

namespace GunGrid.Sim;

public enum CommandType
{
    Move, AttackMove, Attack, Stop, Hold, Gather, Build, TrainWorker, Produce, CancelQueue,
    SaveDesign, Dismantle, EquipHero, Resurrect, Rally, AutoGroup, Pickup, OpenChest, Buy, Sell, Upgrade, Lock, Return, Sneak, Surrender, Group,
    /// <summary>The player is gone and the AI goes on for them. Only the host of a multiplayer match gives it.</summary>
    Leave,
    /// <summary>A quick message to the own side about a place. Arg is a Signal. AI team mates act on some of them.</summary>
    Signal,
}

/// <summary>Quick messages to the own side.</summary>
public enum Signal { Attack, Help, FallBack, OnMyWay, EnemyHere, Yes, No, Thanks }

/// <summary>One module in a submitted layout, referring to an owned module by uid.</summary>
public sealed record LayoutItem(int Uid, int X, int Y, int Rot);

/// <summary>Everything a player, the AI or the playtest bridge can do. All of them submit these.</summary>
public sealed class Command
{
    public CommandType Type { get; init; }
    public int Team { get; set; }
    public int[] Units { get; init; } = [];
    public int Target { get; init; }
    public float X { get; init; }
    public float Y { get; init; }
    /// <summary>Design id, control group, shop slot, module uid or queue index (-1 cancels an upgrade), depending on the type. Lock: 1 locks, 0 unlocks. Group: 1 to 10, with Target 1 to add and 0 to replace.</summary>
    public int Arg { get; init; }
    /// <summary>For Build: depot, factory1 or turret. For SaveDesign: the name.</summary>
    public string? Text { get; init; }
    public int Grid { get; init; }
    public LayoutItem[]? Layout { get; init; }
    /// <summary>Add to the unit's order list instead of replacing it (Shift-click).</summary>
    public bool Queue { get; init; }

    internal Vector2 Pos => new(X, Y);
}

/// <summary>Something that happened this tick, for graphics and sound only.</summary>
public enum EventType { Shot, Hit, Explosion, Chain, Death, Built, Produced, Chest, Pickup, Deposit, Message, Crit, PlayerOut, Signal, PlayerLeft, Heal, Bubble }
/// <remarks>Heal and Bubble: Id has started to. PlayerLeft: the AI goes on for Team, Text says why. Signal: Id is the Signal, A the place; only for the side of Team. Chain: Id is the unit the arc leaves, Parent the one it strikes. Explosion: Id is the unit hit directly, or 0.</remarks>
public readonly record struct SimEvent(EventType Type, Vector2 A, Vector2 B, int Id = 0, int Team = -1, DamageType Damage = 0, string? Text = null, int Parent = 0);
