using NUnit.Framework;

namespace Tests.EditMode.Missions
{
    public sealed class DuoPartnerCreditTests
    {
        private static RaidParticipantId Id(int value)
        {
            Assert.That(RaidParticipantId.TryCreate(value, out RaidParticipantId id), Is.True);
            return id;
        }

        private static bool Eligible(
            bool sameTeam = true,
            int killer = 1,
            int partner = 2,
            int victim = 3,
            string killerGeneration = "raid-a",
            string partnerGeneration = "raid-a",
            bool raiding = true) =>
            DuoPartnerCredit.IsEligible(
                sameTeam, Id(killer), Id(partner), Id(victim), killerGeneration, partnerGeneration, raiding);

        [Test]
        public void SameDuoSameRaidGenerationAndRaiding_IsEligible() =>
            Assert.That(Eligible(), Is.True);

        [Test]
        public void DifferentRaidGeneration_IsNotEligible() =>
            Assert.That(Eligible(partnerGeneration: "raid-b"), Is.False);

        [TestCase("", "")]
        [TestCase(null, null)]
        [TestCase("raid-a", "")]
        [TestCase("", "raid-a")]
        public void EmptyRaidGeneration_IsNotEligible(string killerGeneration, string partnerGeneration) =>
            Assert.That(Eligible(killerGeneration: killerGeneration, partnerGeneration: partnerGeneration), Is.False);

        [Test]
        public void PartnerIsTheVictim_IsNotEligible() =>
            Assert.That(Eligible(partner: 3, victim: 3), Is.False);

        [Test]
        public void PartnerIsTheKiller_IsNotEligible() =>
            Assert.That(Eligible(partner: 1), Is.False);

        [Test]
        public void DifferentTeam_IsNotEligible() =>
            Assert.That(Eligible(sameTeam: false), Is.False);

        [Test]
        public void PartnerNotRaiding_IsNotEligible() =>
            Assert.That(Eligible(raiding: false), Is.False);

        [Test]
        public void SoloKillerWithoutPartnerId_IsNotEligible() =>
            Assert.That(DuoPartnerCredit.IsEligible(true, Id(1), default, Id(3), "raid-a", "raid-a", true), Is.False);
    }
}
