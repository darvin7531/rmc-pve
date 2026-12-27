using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace Content.Shared._RMCPvE;

[Serializable, NetSerializable]
public enum PveClass : byte
{
    Rifleman,
    Engineer,
    Corpsman,
    Specialist,
}

[Serializable, NetSerializable]
public enum PveSpecialization : byte
{
    None,
    Sniper,
    Scout,
    Grenadier,
    Demolitionist,
    Pyro,
}

[DataRecord]
[Serializable, NetSerializable]
public readonly partial record struct PveTraining(PveClass Class, PveSpecialization Specialization = PveSpecialization.None)
{
    public PveTraining Validated()
    {
        if (!Enum.IsDefined(Class))
            return default;
        if (Class != PveClass.Specialist)
            return new(Class);
        return Specialization != PveSpecialization.None && Enum.IsDefined(Specialization)
            ? this : new(Class, PveSpecialization.Sniper);
    }

    public string Name => Class == PveClass.Specialist
        ? Loc.GetString("rmc-pve-class-specialization", ("role", Loc.GetString($"rmc-pve-class-{Specialization}")))
        : Loc.GetString($"rmc-pve-class-{Class}");
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class PveClassComponent : Component
{
    [AutoNetworkedField] public PveTraining Training;
}
