using Robust.Shared.GameStates;

namespace Content.Shared._RMCPvE;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class PvePartyComponent : Component
{
    [AutoNetworkedField] public EntityUid Leader;
}
