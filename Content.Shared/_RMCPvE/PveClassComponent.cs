using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace Content.Shared._RMCPvE;

[Serializable, NetSerializable]
public enum PveClass : byte
{
    Rifleman,
    Engineer,
    Corpsman,
    Sniper,
    Scout,
    Grenadier,
    Demolitionist,
    Pyro,
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class PveClassComponent : Component
{
    [AutoNetworkedField] public PveClass Class;
}
