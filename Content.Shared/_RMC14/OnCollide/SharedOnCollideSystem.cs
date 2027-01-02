using Content.Shared._RMC14.Armor.ThermalCloak;
using Content.Shared._RMC14.Atmos;
using Content.Shared._RMC14.Stun;
using Content.Shared._RMC14.Xenonids;
using Content.Shared._RMC14.Xenonids.Hive;
using Content.Shared._RMC14.Xenonids.Projectile;
using Content.Shared._RMC14.Xenonids.Projectile.Spit;
using Content.Shared._RMC14.Xenonids.Rest;
using Content.Shared.Damage;
using Content.Shared.Mobs.Systems;
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Content.Shared.Whitelist;
using Robust.Shared.Map;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;

namespace Content.Shared._RMC14.OnCollide;

public abstract partial class SharedOnCollideSystem : EntitySystem
{
    [Dependency] private Robust.Shared.Network.INetManager _net = default!;
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedStunSystem _stun = default!;
    [Dependency] private ThermalCloakSystem _cloak = default!;
    [Dependency] private EntityWhitelistSystem _whitelist = default!;
    [Dependency] private XenoSpitSystem _xenoSpit = default!;
    [Dependency] private SharedXenoHiveSystem _hive = default!;
    [Dependency] private XenoSystem _xeno = default!;
    [Dependency] private RMCSizeStunSystem _size = default!;
    [Dependency] private StandingStateSystem _standing = default!;

    private EntityQuery<CollideChainComponent> _collideChainQuery;
    private EntityQuery<DamageOnCollideComponent> _damageOnCollideQuery;

    private readonly List<Entity<DamageOnCollideComponent>> _damageOnCollide = new();

    // Only track actual contacts. Scanning every burning tile on every deletion is quadratic.
    private readonly Dictionary<EntityUid, HashSet<EntityUid>> _hitBy = new();

    public override void Initialize()
    {
        _collideChainQuery = GetEntityQuery<CollideChainComponent>();
        _damageOnCollideQuery = GetEntityQuery<DamageOnCollideComponent>();

        SubscribeLocalEvent<DamageOnCollideComponent, StartCollideEvent>(OnStartCollide);
        SubscribeLocalEvent<DamageOnCollideComponent, EndCollideEvent>(OnEndCollide);
        SubscribeLocalEvent<DamageOnCollideComponent, ComponentShutdown>(OnShutdown);
        if (_net.IsServer)
        {
            EntityManager.EntityDeleted += ForgetTarget;
            SubscribeLocalEvent<CollideChainComponent, ComponentShutdown>(OnChainShutdown);
        }
    }

    public override void Shutdown()
    {
        EntityManager.EntityDeleted -= ForgetTarget;
        _hitBy.Clear();
    }

    private void Track(EntityUid target, EntityUid source)
    {
        if (!_net.IsServer)
            return;

        if (!_hitBy.TryGetValue(target, out var sources))
            _hitBy.Add(target, sources = new());
        sources.Add(source);
    }

    private void Untrack(EntityUid target, EntityUid source)
    {
        if (_hitBy.TryGetValue(target, out var sources) && sources.Remove(source) && sources.Count == 0)
            _hitBy.Remove(target);
    }

    private void ForgetTarget(Entity<MetaDataComponent> target)
    {
        if (!_hitBy.Remove(target.Owner, out var sources))
            return;

        // Neither networked hit set may serialize a deleted entity. Keep live hits until rehit or shutdown.
        foreach (var source in sources)
        {
            if (TerminatingOrDeleted(source))
                continue;
            if (_damageOnCollideQuery.TryComp(source, out var damage) && damage.Damaged.Remove(target.Owner))
                Dirty(source, damage);
            if (_collideChainQuery.TryComp(source, out var chain) && chain.Hit.Remove(target.Owner))
                Dirty(source, chain);
        }
    }

    private void OnChainShutdown(Entity<CollideChainComponent> ent, ref ComponentShutdown args)
    {
        foreach (var target in ent.Comp.Hit)
            Untrack(target, ent.Owner);
    }

    private void OnStartCollide(Entity<DamageOnCollideComponent> ent, ref StartCollideEvent args)
    {
        OnCollide(ent, args.OtherEntity);
    }

    private void OnEndCollide(Entity<DamageOnCollideComponent> ent, ref EndCollideEvent args)
    {
        if (!ent.Comp.CanRehit)
            return;

        if (ent.Comp.Damaged.Remove(args.OtherEntity))
        {
            Untrack(args.OtherEntity, ent.Owner);
            Dirty(ent);
        }
    }

    private void OnShutdown(Entity<DamageOnCollideComponent> ent, ref ComponentShutdown args)
    {
        foreach (var target in ent.Comp.Damaged)
            Untrack(target, ent.Owner);
        if (ent.Comp.Chain is not { } chain)
            return;

        CleanupChain(chain, ent.Owner);
    }

    private void OnCollide(Entity<DamageOnCollideComponent> ent, EntityUid other, bool firstHit = false)
    {
        if (ent.Comp.Disabled)
            return;

        if (ent.Comp.Damaged.Contains(other))
            return;

        if (!_whitelist.IsWhitelistPassOrNull(ent.Comp.Whitelist, other))
            return;

        if (!ent.Comp.DamageDead && _mobState.IsDead(other))
            return;

        if (_hive.FromSameHive(ent.Owner, other))
            return;

        if (ent.Comp.Fire && HasComp<RMCImmuneToFireTileDamageComponent>(other))
            return;

        if (HasComp<UncloakOnHitComponent>(ent.Owner))
            _cloak.TrySetInvisibility(other, false, true);

        ent.Comp.Damaged.Add(other);
        Track(other, ent.Owner);
        Dirty(ent);

        var bonusDamage = false;

        if (ent.Comp.AcidComboDamage != null && ent.Comp.AcidComboDamageChain != null && _xenoSpit.EnhanceAcid(other, ent.Comp.AcidComboMaxTier))
        {
            _stun.TryParalyze(other, ent.Comp.AcidComboParalyze, true);
            bonusDamage = true;
        }

        var didEmote = false;
        if (ent.Comp.Chain == null || AddToChain(ent.Comp.Chain.Value, other))
        {
            var damage = firstHit && ent.Comp.InitialHitDamageBonus != null ?
                ent.Comp.Damage + ent.Comp.InitialHitDamageBonus :
                ent.Comp.Damage;
            if (bonusDamage && ent.Comp.AcidComboDamage != null)
                damage += ent.Comp.AcidComboDamage;

            if (ent.Comp.Acidic)
                damage = _xeno.TryApplyXenoAcidDamageMultiplier(other, damage);
            _damageable.TryChangeDamage(other, damage, ent.Comp.IgnoreResistances, armorPiercing: ent.Comp.ArmorPenetration);
            DoEmote(ent, other);
            didEmote = true;
        }
        else
        {
            var damage = ent.Comp.ChainDamage;

            if (bonusDamage && ent.Comp.AcidComboDamageChain != null)
                damage += ent.Comp.AcidComboDamageChain;

            if (ent.Comp.Acidic)
                damage = _xeno.TryApplyXenoAcidDamageMultiplier(other, damage);
            _damageable.TryChangeDamage(other, damage, ent.Comp.IgnoreResistances);
        }

        if (ent.Comp.Paralyze > TimeSpan.Zero && !_standing.IsDown(other) && !HasComp<XenoRestingComponent>(ent) && (!_size.TryGetSize(other, out var size) || size < RMCSizes.Big))
        {
            _stun.TryParalyze(other, ent.Comp.Paralyze, true);

            if (!didEmote)
                DoEmote(ent, other);
        }

        var ev = new DamageCollideEvent(other);
        RaiseLocalEvent(ent, ref ev);
    }

    protected virtual void DoEmote(Entity<DamageOnCollideComponent> ent, EntityUid other)
    {
    }

    private bool AddToChain(Entity<CollideChainComponent?> chain, EntityUid add)
    {
        if (!_collideChainQuery.Resolve(chain, ref chain.Comp, false))
            return true;

        if (chain.Comp.Hit.Add(add))
        {
            Track(add, chain.Owner);
            Dirty(chain);
            return true;
        }

        return false;
    }

    public Entity<CollideChainComponent> SpawnChain()
    {
        var ent = Spawn(null, MapCoordinates.Nullspace);
        var comp = EnsureComp<CollideChainComponent>(ent);
        return (ent, comp);
    }

    public void SetChain(Entity<DamageOnCollideComponent?> ent, EntityUid chain)
    {
        if (!_damageOnCollideQuery.Resolve(ent, ref ent.Comp, false))
            return;

        if (ent.Comp.Chain is { } oldChain && oldChain != chain)
            CleanupChain(oldChain, ent.Owner);

        ent.Comp.Chain = chain;
        Dirty(ent);
    }

    public void CleanupChain(EntityUid? chain, EntityUid? skip = null)
    {
        if (chain is not { } chainId || TerminatingOrDeleted(chainId))
            return;

        var query = EntityQueryEnumerator<DamageOnCollideComponent>();
        while (query.MoveNext(out var uid, out var comp))
        {
            if (comp.Chain == chainId && uid != skip && !TerminatingOrDeleted(uid))
                return;
        }

        Del(chainId);
    }

    public DamageSpecifier GetCollideDamage(Entity<DamageOnCollideComponent> ent)
    {
        return ent.Comp.Damage;
    }

    public void DisableDamageOnCollide(Entity<DamageOnCollideComponent?> ent)
    {
        if (!_damageOnCollideQuery.Resolve(ent, ref ent.Comp, false))
            return;

        ent.Comp.Disabled = true;
        Dirty(ent);
    }

    public override void Update(float frameTime)
    {
        _damageOnCollide.Clear();

        try
        {
            var query = EntityQueryEnumerator<DamageOnCollideComponent>();
            while (query.MoveNext(out var uid, out var comp))
            {
                if (comp.InitDamaged)
                    continue;

                comp.InitDamaged = true;
                _damageOnCollide.Add((uid, comp));
            }

            foreach (var entity in _damageOnCollide)
            {
                foreach (var contact in _physics.GetEntitiesIntersectingBody(entity, (int) entity.Comp.Collision))
                {
                    OnCollide(entity, contact, true);
                }
            }
        }
        finally
        {
            _damageOnCollide.Clear();
        }
    }
}
