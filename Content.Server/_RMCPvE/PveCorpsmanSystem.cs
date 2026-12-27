using Content.Server._RMC14.Medical.IV;
using Content.Shared._RMC14.Medical.IV;
using Content.Shared._RMC14.Medical.Scanner;
using Content.Shared._RMC14.Medical.Surgery;
using Content.Shared._RMC14.Medical.Surgery.Conditions;
using Content.Shared._RMCPvE;
using Content.Shared.Buckle.Components;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.Chemistry.Hypospray.Events;
using Content.Shared.Foldable;
using Content.Shared.Mobs.Components;
using Content.Shared.Nutrition;
using Content.Shared.Nutrition.EntitySystems;
using Content.Shared.Storage.Components;
using Robust.Shared.Containers;

namespace Content.Server._RMCPvE;

public sealed partial class PveCorpsmanSystem : EntitySystem
{
    public override void Initialize()
    {
        SubscribeLocalEvent<DeployFoldableComponent, FoldAttemptEvent>(OnDeploy);
        SubscribeLocalEvent<MobStateComponent, BuckleAttemptEvent>(OnBuckle);
        SubscribeLocalEvent<MobStateComponent, InsertIntoEntityStorageAttemptEvent>(OnInsert);
        SubscribeLocalEvent<MobStateComponent, ContainerGettingInsertedAttemptEvent>(OnContainerInsert);
        SubscribeLocalEvent<MobStateComponent, TargetBeforeHyposprayInjectsEvent>(OnInjection);
        SubscribeLocalEvent<PillComponent, ConsumeDoAfterEvent>(OnPill, before: [typeof(FoodSystem)]);
        SubscribeLocalEvent<CMSurgeryComponent, CMSurgeryValidEvent>(OnSurgery);
        SubscribeLocalEvent<SolutionContainerManagerComponent, AttachBloodPackDoAfterEvent>(OnTransfusion, before: [typeof(IVDripSystem)]);
        SubscribeLocalEvent<HealthScannerComponent, BoundUIClosedEvent>(OnScannerClosed);
    }

    private bool InHub(EntityUid entity) => HasComp<PveHubMapComponent>(Transform(entity).MapUid);

    private void OnDeploy(Entity<DeployFoldableComponent> item, ref FoldAttemptEvent args)
    {
        if (args.Comp.IsFolded && InHub(item) && MetaData(item).EntityPrototype?.ID is
            "CMRollerBedSpawnFolded" or "CMPortableSurgicalBedSpawnFolded" or "CMStasisBagFolded" or "CMBodyBagFolded")
            args.Cancelled = true;
    }

    // Also cover already deployed equipment, without disabling ordinary seats or lockers.
    private void OnBuckle(Entity<MobStateComponent> patient, ref BuckleAttemptEvent args)
    {
        if (InHub(patient) && HasComp<DeployFoldableComponent>(args.Strap.Owner))
            args.Cancelled = true;
    }

    private void OnInsert(Entity<MobStateComponent> patient, ref InsertIntoEntityStorageAttemptEvent args)
    {
        if (InHub(patient) && HasComp<DeployFoldableComponent>(args.Container))
            args.Cancelled = true;
    }

    // Insert can be called without EntityStorage.CanInsert, including by other systems.
    private void OnContainerInsert(Entity<MobStateComponent> patient, ref ContainerGettingInsertedAttemptEvent args)
    {
        if (HasComp<DeployFoldableComponent>(args.Container.Owner) && (InHub(patient) || InHub(args.Container.Owner)))
            args.Cancel();
    }

    private void OnInjection(Entity<MobStateComponent> patient, ref TargetBeforeHyposprayInjectsEvent args)
    {
        if (args.EntityUsingHypospray != patient.Owner && InHub(patient))
            args.Cancel();
    }

    private void OnPill(Entity<PillComponent> pill, ref ConsumeDoAfterEvent args)
    {
        if (args.Target is { } target && target != args.User && InHub(target))
            args.Handled = true;
    }

    private void OnSurgery(Entity<CMSurgeryComponent> surgery, ref CMSurgeryValidEvent args)
    {
        if (InHub(args.Body))
            args.Cancelled = true;
    }

    private void OnTransfusion(Entity<SolutionContainerManagerComponent> pack, ref AttachBloodPackDoAfterEvent args)
    {
        if (args.Target is { } target && InHub(target))
            args.Handled = true;
    }

    // A previous patient must not become an external entity reference in a locker snapshot.
    private void OnScannerClosed(Entity<HealthScannerComponent> scanner, ref BoundUIClosedEvent args)
    {
        if (!InHub(scanner) && !HasComp<PveRaidMapComponent>(Transform(scanner).MapUid))
            return;
        scanner.Comp.Target = null;
        Dirty(scanner);
    }
}
