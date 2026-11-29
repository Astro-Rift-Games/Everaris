using NUnit.Framework;

namespace Tests.EditMode.Abilities
{
    /// <summary>
    /// TASK-324: a player is a valid enemy only as a confirmed rival. Unknown affiliation fails closed and a
    /// teammate is never an enemy target, whatever the Friendly Fire setting (Docs 15 §6.2/§7.4, 19 §7.4).
    /// </summary>
    public sealed class AbilityRivalTargetingTests
    {
        [TestCase(true, false, ExpectedResult = true)]
        [TestCase(true, true, ExpectedResult = false)]
        [TestCase(false, false, ExpectedResult = false)]
        [TestCase(false, true, ExpectedResult = false)]
        public bool RivalRule_IsKnownAffiliationAndNotATeammate(bool affiliationKnown, bool isInitialTeammate) =>
            AbilityTargetPredicate.IsRivalPlayerEligible(affiliationKnown, isInitialTeammate);

        // The participant-identity overload serves flights whose shooter may be gone (TASK-324 T4/T5).
        [Test]
        public void ParticipantOverload_AcceptsALivingCreatureWhateverTheShooterParticipant()
        {
            Assert.That(RaidParticipantId.TryCreate(3, out RaidParticipantId participant), Is.True);
            Assert.That(AbilityTargetPredicate.IsValidEnemy(new EntityId(1), participant, new CreatureStub()), Is.True);
            Assert.That(AbilityTargetPredicate.IsValidEnemy(new EntityId(1), default, new CreatureStub()), Is.True);
        }

        [Test]
        public void ParticipantOverload_RejectsADeadOrUndamageableCreatureAndTheCasterItself()
        {
            Assert.That(AbilityTargetPredicate.IsValidEnemy(new EntityId(1), default,
                new CreatureStub { IsAlive = false }), Is.False);
            Assert.That(AbilityTargetPredicate.IsValidEnemy(new EntityId(1), default,
                new CreatureStub { CanReceiveDamage = false }), Is.False);
            Assert.That(AbilityTargetPredicate.IsValidEnemy(new EntityId(2), default, new CreatureStub()), Is.False,
                "The shooter's own entity is never its enemy.");
        }

        [Test]
        public void ParticipantOverload_RejectsACharacterThatIsNeitherACreatureNorAPlayerAvatar()
        {
            Assert.That(RaidParticipantId.TryCreate(3, out RaidParticipantId participant), Is.True);
            Assert.That(AbilityTargetPredicate.IsValidEnemy(new EntityId(1), participant, new CharacterStub()), Is.False);
        }

        // The resolved-manager overload serves per-tick loops; an unresolved manager never makes a player an enemy.
        [Test]
        public void ResolvedManagerOverload_WithoutAManager_KeepsCreaturesAndRejectsOtherCharacters()
        {
            Assert.That(RaidParticipantId.TryCreate(3, out RaidParticipantId participant), Is.True);
            Assert.That(AbilityTargetPredicate.IsValidEnemy(new EntityId(1), participant, new CreatureStub(),
                (NetworkSpawnManager)null), Is.True);
            Assert.That(AbilityTargetPredicate.IsValidEnemy(new EntityId(1), participant, new CharacterStub(),
                (NetworkSpawnManager)null), Is.False);
            Assert.That(AbilityTargetPredicate.IsValidEnemy(new EntityId(1), participant,
                new CreatureStub { IsAlive = false }, (NetworkSpawnManager)null), Is.False);
        }

        // Entity id 2 stands for the character under test.
        private class CharacterStub : ICharacter, IDamageable
        {
            public EntityId Id => new EntityId(2);
            public bool IsAlive { get; set; } = true;
            public bool CanReceiveDamage { get; set; } = true;
            public DamageResult ApplyDamage(in DamageRequest request) => default;
        }

        private sealed class CreatureStub : CharacterStub, IAbilityEnemyTarget { }
    }
}
