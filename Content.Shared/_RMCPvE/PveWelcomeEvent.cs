using Robust.Shared.Serialization;

namespace Content.Shared._RMCPvE;

[Serializable, NetSerializable]
public sealed class PveWelcomeEvent(NetEntity marine) : EntityEventArgs
{
    public readonly NetEntity Marine = marine;
}
