using Robust.Shared.Serialization;

namespace Content.Shared._RMCPvE;

[RegisterComponent]
public sealed partial class PveTerminalComponent : Component
{
    [DataField(required: true)] public PveService Service;
}

[Serializable, NetSerializable]
public sealed record PveQuestOffer(string Id, string Name, string Title, string Briefing, int Reward, string? Locked,
    string Category, string Risk, string Bonuses);

public enum PveService { Ops, Launch, Locker, Med, Arms, Ammo, Mods, Gear, Food, Call, Return, Liaison, Dispatcher }

[Serializable, NetSerializable]
public enum PveTerminalKey { Main }

[Serializable, NetSerializable]
public sealed class PveSelect(string action = "", string value = "") : BoundUserInterfaceMessage
{
    public readonly string Action = action;
    public readonly string Value = value;
}

// Locker rows append a prototype to label/action/value. Shop rows also include price and category.
[Serializable, NetSerializable]
public sealed class PvePanel(PveService service, string title, string heading, string briefing, string result, string[][] rows,
    string? contract = null, bool canPlan = false, long balance = 0, PveQuestOffer[]? offers = null) : BoundUserInterfaceMessage
{
    public readonly PveService Service = service;
    public readonly string? Contract = contract;
    public readonly PveQuestOffer[] Offers = offers ?? [];
    public readonly bool CanPlan = canPlan;
    public readonly long Balance = balance;
    public readonly string Heading = heading;
    public readonly string Title = title;
    public readonly string Briefing = briefing;
    public readonly string Result = result;
    public readonly string[][] Rows = rows;
}
