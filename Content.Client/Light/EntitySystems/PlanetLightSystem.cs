using Content.Shared.CCVar;
using Robust.Client.Graphics;
using Robust.Shared.Configuration;

namespace Content.Client.Light.EntitySystems;

public sealed partial class PlanetLightSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfgManager = default!;
    [Dependency] private IOverlayManager _overlayMan = default!;

    /// <summary>
    /// Enables / disables the ambient occlusion overlay.
    /// </summary>
    public bool AmbientOcclusion
    {
        get => _ambientOcclusion;
        set
        {
            if (_ambientOcclusion == value)
                return;

            _ambientOcclusion = value;

            if (value)
            {
                _overlayMan.AddOverlay(new AmbientOcclusionOverlay());
            }
            else
            {
                RemoveOverlay<AmbientOcclusionOverlay>();
            }
        }
    }

    private bool _ambientOcclusion;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<GetClearColorEvent>(OnClearColor);

        Subs.CVar(_cfgManager, CCVars.AmbientOcclusion, val => AmbientOcclusion = val, true);

        _overlayMan.AddOverlay(new BeforeLightTargetOverlay());
        _overlayMan.AddOverlay(new RoofOverlay(EntityManager));
        _overlayMan.AddOverlay(new TileEmissionOverlay(EntityManager));
        _overlayMan.AddOverlay(new LightBlurOverlay());
        _overlayMan.AddOverlay(new SunShadowOverlay());
        _overlayMan.AddOverlay(new AfterLightTargetOverlay());
    }

    // Robust removes the overlay from the draw list but does not dispose its render targets.
    private void RemoveOverlay<T>() where T : Overlay
    {
        if (_overlayMan.TryGetOverlay<T>(out var overlay) && _overlayMan.RemoveOverlay(overlay))
            overlay.Dispose();
    }

    private void OnClearColor(ref GetClearColorEvent ev)
    {
        ev.Color = Color.Transparent;
    }

    public override void Shutdown()
    {
        base.Shutdown();
        AmbientOcclusion = false;
        RemoveOverlay<BeforeLightTargetOverlay>();
        RemoveOverlay<RoofOverlay>();
        RemoveOverlay<TileEmissionOverlay>();
        RemoveOverlay<LightBlurOverlay>();
        RemoveOverlay<SunShadowOverlay>();
        RemoveOverlay<AfterLightTargetOverlay>();
    }
}
