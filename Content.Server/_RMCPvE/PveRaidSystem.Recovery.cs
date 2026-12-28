using System;
using System.Collections.Generic;
using Content.Shared._RMCPvE;
using Content.Shared.Clothing.Components;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Player;

namespace Content.Server._RMCPvE;

[RegisterComponent]
public sealed partial class PvePolicyComponent : Component
{
    [DataField] public string Owner = "";
    [DataField] public int Cover;
}

public sealed partial class PveRaidSystem
{
    private const int BodyPay = 200;

    private int PolicyPrice(EntityUid item)
    {
        if (HasComp<PvePolicyComponent>(item) || TerminatingOrDeleted(item) ||
            !HasComp<GunComponent>(item) && !HasComp<ClothingComponent>(item) ||
            MetaData(item).EntityPrototype is not { } proto || !_stash.Supported(item))
            return 0;
        return Prices.GetValueOrDefault(proto.ID);
    }

    internal bool Insure(EntityUid user, string token)
    {
        if (!HasComp<PveHubMapComponent>(Transform(user).MapUid) || !CanTravel(user) ||
            _hands.GetActiveItem(user) is not { } item || PolicyPrice(item) is not (> 0 and var price) ||
            token != SaleToken(item, price / 10) || !Charge(user, price / 10))
            return false;
        var policy = AddComp<PvePolicyComponent>(item);
        policy.Owner = Comp<ActorComponent>(user).PlayerSession.UserId.UserId.ToString("N");
        policy.Cover = price / 2;
        return true;
    }

    private void StartPolicies(PveRaidMapComponent raid)
    {
        var policies = EntityQueryEnumerator<PvePolicyComponent>();
        while (policies.MoveNext(out var item, out var policy))
        {
            var holder = item;
            while (_containers.TryGetContainingContainer(holder, out var parent))
                holder = parent.Owner;
            if (!raid.Accounts.TryGetValue(holder, out var account) || account.UserId.ToString("N") != policy.Owner)
                continue;
            raid.Policies.Add((holder, item, policy.Cover));
            RemComp<PvePolicyComponent>(item);
        }
    }

    private void DropTag(EntityUid member)
    {
        var xf = Transform(member);
        if (!TryComp(xf.MapUid, out PveRaidMapComponent? raid) || raid.Closed ||
            !raid.Accounts.ContainsKey(member) || raid.Tags.ContainsKey(member))
            return;
        var tag = Spawn("PveCasualtyTag", xf.Coordinates);
        raid.Tags.Add(member, tag);
        _meta.SetEntityName(tag, Loc.GetString("pve-tag-name", ("name", Name(member))));
        Notify(raid.Homes.Keys, Loc.GetString("pve-fallen", ("name", Name(member)), ("pay", $"${BodyPay}")));
    }

    private void RecoveryPay(PveRaidMapComponent raid, EntityUid? pilot)
    {
        foreach (var (member, tag) in raid.Tags)
        {
            if (Exists(member) && !_mobs.IsDead(member))
                continue;
            var owner = raid.Accounts[member].UserId;
            foreach (var policy in raid.Policies)
            {
                if (policy.Holder == member && !Aboard(policy.Item, raid, raid.Cargo, null))
                    raid.Compensation[owner] = raid.Compensation.GetValueOrDefault(owner) + policy.Cover;
            }
            if (pilot is not { } survivor)
                continue;
            if (Exists(member) && Transform(member).ParentUid == raid.Alamo && Transform(member).MapUid == raid.Transit)
            {
                var recipient = raid.Accounts[survivor].UserId;
                raid.Compensation[recipient] = raid.Compensation.GetValueOrDefault(recipient) + BodyPay;
                Notify(raid.Homes.Keys, Loc.GetString("pve-body-returned", ("name", Name(member)),
                    ("pilot", Name(survivor)), ("pay", $"${BodyPay}")));
            }
            if (Aboard(tag, raid, raid.Cargo, null))
                Notify(raid.Homes.Keys, Loc.GetString("pve-tag-returned", ("tag", Name(tag))));
        }
    }
}
