using NUnit.Framework;
using UnityEngine;

public sealed class TrapPlayerTargetRulesTests
{
    [TestCase(false, true, true, false, false, true)]
    [TestCase(true, true, true, false, false, false)]
    [TestCase(false, false, true, false, false, false)]
    [TestCase(false, true, false, false, false, false)]
    [TestCase(false, true, false, true, false, false)]
    [TestCase(false, true, true, true, false, false)]
    [TestCase(false, true, true, false, true, false)]
    public void Eligibility_RequiresConfirmedLivingUnprotectedRival(bool self, bool canReceive,
        bool known, bool teammate, bool protectedState, bool expected)
    {
        Assert.That(TrapPlayerTargetRules.IsEligible(self, canReceive, known, teammate, protectedState),
            Is.EqualTo(expected));
    }

    [Test]
    public void UnresolvedCasterParticipant_NeverTargetsAnyone()
    {
        Assert.That(TrapPlayerTargetRules.IsValidTarget(default, null, null), Is.False);
    }

    [TestCase(1f, 5, 4f, 9, true, Description = "Nearer wins whatever the id")]
    [TestCase(4f, 5, 1f, 9, false, Description = "Farther never wins")]
    [TestCase(2f, 3, 2f, 9, true, Description = "Exact tie goes to the lower entity id")]
    [TestCase(2f, 9, 2f, 3, false, Description = "Exact tie never goes to the higher entity id")]
    [TestCase(2f, 3, 2f, 3, false, Description = "The same candidate does not replace itself")]
    [TestCase(100f, 1, float.PositiveInfinity, int.MaxValue, true, Description = "Any candidate beats no choice")]
    public void TriggerChoice_IsTheNearestCandidateWithTheLowestIdOnATie(float sqrDistance, int candidateId,
        float bestSqrDistance, int bestId, bool expected)
    {
        Assert.That(NetworkTrap.IsPreferredCandidate(sqrDistance, candidateId, bestSqrDistance, bestId),
            Is.EqualTo(expected));
    }

    [Test]
    public void UnspawnedEffect_ReportsInactiveAndRefusesMutationWithoutReadingNetworkState()
    {
        var owner = new GameObject("UnspawnedImmobilizationTest");
        try
        {
            var effect = owner.AddComponent<PlayerImmobilizationNetworkEffect>();
            Assert.That(effect.IsActive, Is.False);
            Assert.That(effect.IsReadyToApply, Is.False);
            Assert.That(effect.TryApply(3f), Is.False);
            Assert.That(effect.TryPurify(), Is.False);
        }
        finally
        {
            Object.DestroyImmediate(owner);
        }
    }
}
