using System.Numerics;
using Robust.Shared.Prototypes;

namespace Content.Server._RMCPvE;

public enum PveObjectiveKind { Extract, Destroy, Eliminate, Recover, Sample, Power, Relay, Defend, Deliver }
public enum PveScenario { Colony, Training, Ambush }

[Prototype("pveObjective")]
public sealed partial class PveObjectivePrototype : IPrototype
{
    [IdDataField] public string ID { get; private set; } = default!;
    [DataField(required: true)] public PveObjectiveKind Kind;
    [DataField(required: true)] public EntProtoId Target;
    [DataField] public int Count = 1;
    [DataField] public Vector2? Position;
    [DataField] public List<Vector2> Sites = new();
    [DataField] public EntProtoId? Product;
    [DataField] public LocId? Action;
    [DataField] public LocId? Task;
    [DataField] public int GmBonus;
    [DataField] public int Seconds;
    [DataField] public EntProtoId? Tool;
    [DataField(required: true)] public LocId Pending;
    [DataField(required: true)] public LocId Done;
}

[Prototype("pveQuest")]
public sealed partial class PveQuestPrototype : IPrototype
{
    [IdDataField] public string ID { get; private set; } = default!;
    [DataField(required: true)] public LocId Name;
    [DataField(required: true)] public LocId Title;
    [DataField(required: true)] public LocId Briefing;
    [DataField] public PveScenario Scenario = PveScenario.Colony;
    [DataField] public int Order;
    [DataField] public LocId Category = "pve-category-scout";
    [DataField] public LocId Risk = "pve-risk-low";
    [DataField] public Dictionary<ProtoId<PveObjectivePrototype>, int> Bonuses = new();
    [DataField] public bool QuickStart;
    [DataField] public bool Repeatable = true;
    [DataField] public int MentorReward;
    [DataField] public List<ProtoId<PveQuestPrototype>> Requires = new();
    [DataField] public List<ProtoId<PveQuestPrototype>> RequiresAny = new();
    [DataField] public bool DispatchOnly;
    [DataField(required: true)] public List<ProtoId<PveObjectivePrototype>> Objectives = new();
    [DataField(required: true)] public int Reward;
}
