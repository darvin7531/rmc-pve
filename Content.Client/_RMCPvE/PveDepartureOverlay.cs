using Robust.Client.Graphics;
using Robust.Shared.Enums;

namespace Content.Client._RMCPvE;

public sealed partial class PveDepartureOverlay(EntityUid marine) : Overlay
{
    public EntityUid Marine { get; } = marine;
    public float Opacity;
    public override OverlaySpace Space => OverlaySpace.ScreenSpace;

    protected override void Draw(in OverlayDrawArgs args)
    {
        args.ScreenHandle.DrawRect(args.ViewportBounds, Color.Black.WithAlpha(Opacity));
    }
}
