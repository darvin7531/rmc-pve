using Content.Server.Database;
using Content.Shared._RMCPvE;
using Content.Shared.Preferences;
using Robust.Shared.IoC;
using Robust.Shared.Network;

namespace Content.IntegrationTests._RMC14;

[TestFixture]
public sealed class PveClassProfileTest
{
    [Test]
    public async Task ClassBelongsToCharacterSlot()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var db = pair.Server.ResolveDependency<IServerDbManager>();
        var owner = new NetUserId(Guid.NewGuid());
        var original = new HumanoidCharacterProfile().WithFlavorText("Keep this text.");
        var specialist = original.WithTraining(new(PveClass.Specialist, PveSpecialization.Scout));
        Assert.That(original.Training.Class, Is.EqualTo(PveClass.Rifleman));
        Assert.That(original.MemberwiseEquals(specialist), Is.False);

        await db.InitPrefsAsync(owner, original, default);
        await db.SaveCharacterSlotAsync(owner, specialist.WithName("Jane Smith"), 1);
        await db.SaveCharacterSlotAsync(owner, original.WithTraining(new(PveClass.Engineer)), 0);
        var profiles = (await db.GetPlayerPreferencesAsync(owner, default))!;
        Assert.That(((HumanoidCharacterProfile) profiles.Characters[0]).Training.Class, Is.EqualTo(PveClass.Engineer));
        var reloaded = (HumanoidCharacterProfile) profiles.Characters[1];
        Assert.That(reloaded.Training, Is.EqualTo(specialist.Training));
        Assert.That(reloaded.FlavorText, Is.EqualTo(original.FlavorText));

        await pair.Server.WaitAssertion(() =>
        {
            var invalid = reloaded.WithTraining(new((PveClass) byte.MaxValue));
            invalid.EnsureValid(pair.Player!, IoCManager.Instance!);
            Assert.That(invalid.Training.Class, Is.EqualTo(PveClass.Rifleman));
            var mismatched = reloaded.WithTraining(new(PveClass.Rifleman, PveSpecialization.Sniper));
            mismatched.EnsureValid(pair.Player!, IoCManager.Instance!);
            Assert.That(mismatched.Training, Is.EqualTo(new PveTraining(PveClass.Rifleman)));
            Assert.That(Enum.GetValues<PveClass>(), Has.Length.EqualTo(4));
        });
        await pair.CleanReturnAsync();
    }
}
