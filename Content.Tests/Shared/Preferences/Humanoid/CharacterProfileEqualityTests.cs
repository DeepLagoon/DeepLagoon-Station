using System.Collections.Generic;
using Content.Shared.Preferences;
using NUnit.Framework;

namespace Content.Tests.Shared.Preferences.Humanoid;

[TestFixture]
public sealed class CharacterProfileEqualityTests
{
    [Test]
    public void ObjectEqualityUsesTheExistingFieldComparisonWithoutRecursing()
    {
        var profile=new HumanoidCharacterProfile().WithName("Profile equality");
        var clone=profile.Clone();
        Assert.That(profile.MemberwiseEquals(clone),Is.True);
        Assert.That(profile.Equals((object)clone),Is.True);
        Assert.That(profile.Equals((object)profile),Is.True);
        Assert.That(profile.Equals(null),Is.False);
        Assert.That(profile.Equals(new object()),Is.False);
        Assert.That(profile.Equals((object)clone.WithName("Changed")),Is.False);
        Assert.That(profile.Equals((object)clone.WithBankBalance(profile.BankBalance+1)),Is.False);
    }

    [Test]
    public void EqualCopiesWithSeparateCollectionsHaveEqualHashes()
    {
        var profile=new HumanoidCharacterProfile().WithName("Profile hashing").WithJobPriority("Passenger",JobPriority.Medium);
        var clone=profile.Clone();
        Assert.That(clone.JobPriorities,Is.Not.SameAs(profile.JobPriorities));
        Assert.That(clone.Appearance,Is.Not.SameAs(profile.Appearance));
        Assert.That(profile.Equals((object)clone),Is.True);
        Assert.That(clone.GetHashCode(),Is.EqualTo(profile.GetHashCode()));
        Assert.That(new HashSet<HumanoidCharacterProfile> {profile}.Contains(clone),Is.True);
    }
}
