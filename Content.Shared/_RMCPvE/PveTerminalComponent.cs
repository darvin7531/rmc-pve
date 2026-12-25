using Robust.Shared.Serialization;

namespace Content.Shared._RMCPvE;

[RegisterComponent]
public sealed partial class PveTerminalComponent : Component
{
    [DataField(required: true)] public PveService Service;
}

public enum PveService { Ops, Launch, Locker, Med, Arms, Gear, Trade, Food, Call, Return }

[Serializable, NetSerializable]
public enum PveTerminalKey { Main }

[Serializable, NetSerializable]
public sealed class PveSelect(string action = "", string value = "") : BoundUserInterfaceMessage
{
    public readonly string Action = action;
    public readonly string Value = value;
}

[Serializable, NetSerializable]
public sealed class PvePanel(string title, string briefing, string result, string[][] rows) : BoundUserInterfaceMessage
{
    public readonly string Title = title;
    public readonly string Briefing = briefing;
    public readonly string Result = result;
    public readonly string[][] Rows = rows;
}
