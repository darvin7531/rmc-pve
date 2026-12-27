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
        var specialist = original.WithPveClass(PveClass.Scout);
        Assert.That(original.PveClass, Is.EqualTo(PveClass.Rifleman));
        Assert.That(original.MemberwiseEquals(specialist), Is.False);

        await db.InitPrefsAsync(owner, original, default);
        await db.SaveCharacterSlotAsync(owner, specialist.WithName("Jane Smith"), 1);
        await db.SaveCharacterSlotAsync(owner, original.WithPveClass(PveClass.Engineer), 0);
        var profiles = (await db.GetPlayerPreferencesAsync(owner, default))!;
        Assert.That(((HumanoidCharacterProfile) profiles.Characters[0]).PveClass, Is.EqualTo(PveClass.Engineer));
        var reloaded = (HumanoidCharacterProfile) profiles.Characters[1];
        Assert.That(reloaded.PveClass, Is.EqualTo(PveClass.Scout));
        Assert.That(reloaded.FlavorText, Is.EqualTo(original.FlavorText));

        await pair.Server.WaitAssertion(() =>
        {
            var invalid = reloaded.WithPveClass((PveClass) byte.MaxValue);
            invalid.EnsureValid(pair.Player!, IoCManager.Instance!);
            Assert.That(invalid.PveClass, Is.EqualTo(PveClass.Rifleman));
        });
        await pair.CleanReturnAsync();
    }
}