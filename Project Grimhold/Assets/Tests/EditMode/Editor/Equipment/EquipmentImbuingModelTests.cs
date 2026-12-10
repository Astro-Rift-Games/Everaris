#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// TASK-348 S1, S2, S5: the Town instance model carries the optional elemental imbuing, in the weapon modifiers and in the
    /// shield and armor pieces. Every equality, copy and gem installation keeps it; a comparison that ignored it would merge
    /// or lose imbued pieces.
    /// </summary>
    public sealed class EquipmentImbuingModelTests
    {
        private const string PieceId = "0123456789abcdef01234567";
        private const string OtherPieceId = "0123456789abcdef01234568";
        private const string GemId = "2123456789abcdef01234567";

        private static readonly EquipmentImbue FireImbue = new(ImbueElement.Fire);
        private static readonly EquipmentImbue IceImbue = new(ImbueElement.Ice);

        private readonly List<UnityEngine.Object> _created = new();

        [TearDown]
        public void TearDown()
        {
            foreach (UnityEngine.Object created in _created) UnityEngine.Object.DestroyImmediate(created);
            _created.Clear();
        }

        private static WeaponInstanceModifiers Weapon(int sockets = 0, EquipmentImbue imbue = default)
        {
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, sockets, out GemSocketSet set, out string error), Is.True, error);
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, set, imbue, out var modifiers, out error),
                Is.True, error);
            return modifiers;
        }

        private LootDefinition Gem()
        {
            LootDefinition loot = GemTestFactory.CreateLoot(GemType.Fortitude, GemSize.Fragment, out GemDefinition definition);
            _created.Add(loot);
            _created.Add(definition);
            return loot;
        }

        private static GemInstance GemUnit()
        {
            Assert.That(GemInstance.TryCreate(GemId, GemOrigin.Town, GemType.None, out GemInstance unit, out string error), Is.True, error);
            return unit;
        }

        private static GemSocketSet Sockets(GemSocketPieceKind kind, int count)
        {
            Assert.That(GemSocketSet.TryCreate(kind, count, out GemSocketSet set, out string error), Is.True, error);
            return set;
        }

        // ---- weapon modifiers --------------------------------------------------------------------------------------------

        [Test]
        public void AWeaponWithoutAnImbuing_ReportsNone()
        {
            WeaponInstanceModifiers weapon = Weapon();

            Assert.That(weapon.HasImbue, Is.False);
            Assert.That(weapon.Imbue.IsPresent, Is.False);
        }

        [Test]
        public void AWeaponKeepsItsImbuing_ThroughCreateNormalizeAndValidation()
        {
            WeaponInstanceModifiers weapon = Weapon(2, FireImbue);

            Assert.That(weapon.HasImbue, Is.True);
            Assert.That(weapon.Imbue, Is.EqualTo(FireImbue));
            Assert.That(weapon.Normalize().Imbue, Is.EqualTo(FireImbue), "Normalize rebuilds the struct and must not drop the imbuing.");
            Assert.That(weapon.TryValidate(CharacterAttribute.Strength, out string error), Is.True, error);
            Assert.That(weapon.GemSocketCount, Is.EqualTo(2));
        }

        [Test]
        public void AnInvalidImbuing_IsRejectedByCreateAndByValidation()
        {
            GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, 0, out GemSocketSet none, out _);

            bool created = WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, none,
                new EquipmentImbue((ImbueElement)99), out var modifiers, out string error);

            Assert.That(created, Is.False);
            Assert.That(error, Does.Contain("imbuing element"));
            Assert.That(modifiers.HasImbue, Is.False);
        }

        [Test]
        public void TheExistingCreateOverloads_StillBuildAWeaponWithoutAnImbuing()
        {
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, out var plain, out string error), Is.True, error);
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, 1, default, default, out var socketed, out error),
                Is.True, error);

            Assert.That(plain.HasImbue, Is.False);
            Assert.That(socketed.HasImbue, Is.False);
        }

        [Test]
        public void ReplacingTheImbuing_ReplacesItWithoutAccumulatingAndLeavesTheSocketsAlone()
        {
            WeaponInstanceModifiers weapon = Weapon(2, FireImbue);

            Assert.That(weapon.TryWithImbue(IceImbue, out WeaponInstanceModifiers replaced, out string error), Is.True, error);
            Assert.That(replaced.Imbue, Is.EqualTo(IceImbue));
            Assert.That(replaced.GemSocketCount, Is.EqualTo(2));
            Assert.That(weapon.Imbue, Is.EqualTo(FireImbue), "The original is a value and stays as it was.");

            Assert.That(weapon.TryWithImbue(default, out WeaponInstanceModifiers cleared, out error), Is.True, error);
            Assert.That(cleared.HasImbue, Is.False);
        }

        [Test]
        public void WithImbueRejectsAnInvalidValue_AndReturnsTheOriginalUntouched()
        {
            WeaponInstanceModifiers weapon = Weapon(0, FireImbue);

            Assert.That(weapon.TryWithImbue(new EquipmentImbue((ImbueElement)99), out WeaponInstanceModifiers result, out string error), Is.False);

            Assert.That(error, Is.Not.Empty);
            Assert.That(result, Is.EqualTo(weapon));
        }

        [Test]
        public void TwoWeaponsThatDifferOnlyByTheirImbuing_AreNotEqual()
        {
            Assert.That(Weapon(1, FireImbue), Is.Not.EqualTo(Weapon(1)));
            Assert.That(Weapon(1, FireImbue), Is.Not.EqualTo(Weapon(1, IceImbue)));
            Assert.That(Weapon(1, FireImbue), Is.EqualTo(Weapon(1, FireImbue)));
            Assert.That(Weapon(1, FireImbue).Equals((object)Weapon(1, FireImbue)), Is.True);
            Assert.That(Weapon(1, FireImbue).GetHashCode(), Is.EqualTo(Weapon(1, FireImbue).GetHashCode()));
        }

        [Test]
        public void InstallingAGemInAnImbuedWeapon_KeepsTheImbuing()
        {
            Assert.That(Weapon(2, FireImbue).TryInstallGem(Gem(), GemUnit(), out WeaponInstanceModifiers installed, out WeaponGemInstallFailure failure), Is.True);

            Assert.That(failure, Is.EqualTo(WeaponGemInstallFailure.None));
            Assert.That(installed.Imbue, Is.EqualTo(FireImbue));
        }

        // ---- equipment instance: weapons ---------------------------------------------------------------------------------

        [Test]
        public void AWeaponInstance_ReadsItsImbuingFromItsModifiers()
        {
            var instance = new EquipmentInstance(PieceId, Weapon(0, FireImbue));

            Assert.That(instance.Imbue, Is.EqualTo(FireImbue));
            Assert.That(instance.HasImbue, Is.True);
            Assert.That(instance.PieceKind, Is.EqualTo(GemSocketPieceKind.Weapon));
        }

        [Test]
        public void AWeaponImbuingPassedOutsideItsModifiers_IsRejected()
        {
            Assert.Throws<ArgumentException>(() => new EquipmentInstance(PieceId, Weapon(), 0, default, FireImbue));
        }

        [Test]
        public void WithImbueOnAWeapon_ReplacesTheImbuingInsideTheModifiers()
        {
            var instance = new EquipmentInstance(PieceId, Weapon(2, FireImbue));

            EquipmentInstance replaced = instance.WithImbue(IceImbue);
            EquipmentInstance cleared = instance.WithImbue(default);

            Assert.That(replaced.Imbue, Is.EqualTo(IceImbue));
            Assert.That(replaced.Modifiers.Value.Imbue, Is.EqualTo(IceImbue));
            Assert.That(replaced.Modifiers.Value.GemSocketCount, Is.EqualTo(2));
            Assert.That(replaced.InstanceId, Is.EqualTo(PieceId));
            Assert.That(cleared.HasImbue, Is.False);
            Assert.That(instance.Imbue, Is.EqualTo(FireImbue), "The original instance is immutable.");
        }

        // ---- equipment instance: shields and armor -----------------------------------------------------------------------

        [Test]
        public void AnImbuedArmorWithoutSockets_KeepsItsImbuingAndKnowsItIsAnArmorPiece()
        {
            var instance = new EquipmentInstance(PieceId, null, 2, default, FireImbue, GemSocketPieceKind.Chest);

            Assert.That(instance.Imbue, Is.EqualTo(FireImbue));
            Assert.That(instance.ArmorUpgradeLevel, Is.EqualTo(2));
            Assert.That(instance.PieceKind, Is.EqualTo(GemSocketPieceKind.Chest));
            Assert.That(instance.Modifiers.HasValue, Is.False);
        }

        [Test]
        public void AnImbuedShieldWithoutSockets_KeepsItsImbuingAndKnowsItIsAShield()
        {
            var instance = new EquipmentInstance(PieceId, null, 0, default, IceImbue, GemSocketPieceKind.Shield);

            Assert.That(instance.Imbue, Is.EqualTo(IceImbue));
            Assert.That(instance.PieceKind, Is.EqualTo(GemSocketPieceKind.Shield));
        }

        [Test]
        public void AnImbuedPieceWithSockets_TakesItsKindFromTheSocketSet()
        {
            var instance = new EquipmentInstance(PieceId, null, 0, Sockets(GemSocketPieceKind.Shield, 2), FireImbue);

            Assert.That(instance.Imbue, Is.EqualTo(FireImbue));
            Assert.That(instance.PieceKind, Is.EqualTo(GemSocketPieceKind.Shield));
            Assert.That(instance.GemSocketCount, Is.EqualTo(2));
        }

        [Test]
        public void AnImbuedPieceWithoutSocketsAndWithoutAKind_IsRejected_BecauseShieldAndArmorWriteDifferentShapes()
        {
            Assert.Throws<ArgumentException>(() => new EquipmentInstance(PieceId, null, 0, default, FireImbue));
            Assert.Throws<ArgumentException>(() => new EquipmentInstance(PieceId, null, 0, default, FireImbue, GemSocketPieceKind.Weapon));
        }

        [Test]
        public void AKindThatContradictsTheSockets_IsRejected()
        {
            Assert.Throws<ArgumentException>(() => new EquipmentInstance(PieceId, null, 0, Sockets(GemSocketPieceKind.Shield, 1), FireImbue, GemSocketPieceKind.Chest));
        }

        [Test]
        public void AShieldWithAnArmorLevel_IsRejected()
        {
            Assert.Throws<ArgumentException>(() => new EquipmentInstance(PieceId, null, 1, default, FireImbue, GemSocketPieceKind.Shield));
        }

        [Test]
        public void AnInvalidImbuing_IsRejectedByTheInstance()
        {
            Assert.Throws<ArgumentException>(() => new EquipmentInstance(PieceId, null, 0, default, new EquipmentImbue((ImbueElement)99), GemSocketPieceKind.Shield));
        }

        [Test]
        public void ThePieceKindIsOnlyKeptWhenTheInstanceNeedsIt()
        {
            var plain = new EquipmentInstance(PieceId, null, 1, default, default, GemSocketPieceKind.Chest);

            Assert.That(plain.PieceKind, Is.Null);
            Assert.That(plain, Is.EqualTo(new EquipmentInstance(PieceId, null, 1)));
        }

        [Test]
        public void WithImbueOnAnArmorOrShield_ReplacesOrClearsIt()
        {
            var armor = new EquipmentInstance(PieceId, null, 3, default, FireImbue, GemSocketPieceKind.Boots);

            EquipmentInstance replaced = armor.WithImbue(IceImbue);
            EquipmentInstance cleared = armor.WithImbue(default);

            Assert.That(replaced.Imbue, Is.EqualTo(IceImbue));
            Assert.That(replaced.ArmorUpgradeLevel, Is.EqualTo(3), "An imbuing never touches the armor level.");
            Assert.That(cleared.HasImbue, Is.False);
            Assert.That(cleared.PieceKind, Is.Null);
            Assert.That(cleared.ArmorUpgradeLevel, Is.EqualTo(3));
        }

        [Test]
        public void WithImbueOnAPlainNonWeaponPiece_NeedsTheKind()
        {
            var plain = new EquipmentInstance(PieceId, null, 0);

            Assert.Throws<ArgumentException>(() => plain.WithImbue(FireImbue));
            Assert.That(plain.WithImbue(FireImbue, GemSocketPieceKind.Shield).Imbue, Is.EqualTo(FireImbue));
        }

        // ---- equality and hash -------------------------------------------------------------------------------------------

        [Test]
        public void TwoPiecesThatDifferOnlyByTheirImbuing_AreDifferentInstances()
        {
            var imbued = new EquipmentInstance(PieceId, null, 1, default, FireImbue, GemSocketPieceKind.Chest);

            Assert.That(imbued, Is.Not.EqualTo(new EquipmentInstance(PieceId, null, 1)));
            Assert.That(imbued, Is.Not.EqualTo(new EquipmentInstance(PieceId, null, 1, default, IceImbue, GemSocketPieceKind.Chest)));
            Assert.That(imbued, Is.EqualTo(new EquipmentInstance(PieceId, null, 1, default, FireImbue, GemSocketPieceKind.Chest)));
            Assert.That(imbued.GetHashCode(), Is.EqualTo(new EquipmentInstance(PieceId, null, 1, default, FireImbue, GemSocketPieceKind.Chest).GetHashCode()));
            Assert.That(new EquipmentInstance(PieceId, Weapon(0, FireImbue)), Is.Not.EqualTo(new EquipmentInstance(PieceId, Weapon())));
        }

        [Test]
        public void AnImbuedShieldAndAnImbuedArmorOfTheSameLevel_AreNotTheSamePiece()
        {
            Assert.That(new EquipmentInstance(PieceId, null, 0, default, FireImbue, GemSocketPieceKind.Shield),
                Is.Not.EqualTo(new EquipmentInstance(PieceId, null, 0, default, FireImbue, GemSocketPieceKind.Chest)));
        }

        // ---- gem installation keeps the imbuing --------------------------------------------------------------------------

        [TestCase(GemSocketPieceKind.Shield, 0)]
        [TestCase(GemSocketPieceKind.Chest, 2)]
        [TestCase(GemSocketPieceKind.Helmet, 1)]
        public void InstallingAGemInAnImbuedPiece_KeepsTheImbuing(GemSocketPieceKind kind, int armorLevel)
        {
            var piece = new EquipmentInstance(PieceId, null, armorLevel, Sockets(kind, 1), FireImbue);

            Assert.That(piece.TryInstallGem(Gem(), GemUnit(), out EquipmentInstance installed, out WeaponGemInstallFailure failure), Is.True, failure.ToString());

            Assert.That(installed.Imbue, Is.EqualTo(FireImbue));
            Assert.That(installed.ArmorUpgradeLevel, Is.EqualTo(armorLevel));
            Assert.That(installed.TryGetGemSocket(0, out WeaponGemSocket socket), Is.True);
            Assert.That(socket.IsOccupied, Is.True);
        }

        [Test]
        public void InstallingAGemInAnImbuedWeaponInstance_KeepsTheImbuing()
        {
            var weapon = new EquipmentInstance(PieceId, Weapon(1, IceImbue));

            Assert.That(weapon.TryInstallGem(Gem(), GemUnit(), out EquipmentInstance installed, out _), Is.True);

            Assert.That(installed.Imbue, Is.EqualTo(IceImbue));
            Assert.That(installed.InstanceId, Is.EqualTo(PieceId));
        }

        [Test]
        public void AFailedInstallation_ReturnsTheImbuedInstanceUnchanged()
        {
            var piece = new EquipmentInstance(PieceId, null, 0, Sockets(GemSocketPieceKind.Helmet, 1), FireImbue);
            Assert.That(piece.TryInstallGem(Gem(), GemUnit(), out EquipmentInstance full, out _), Is.True);

            Assert.That(full.TryInstallGem(Gem(), GemUnit(), out EquipmentInstance result, out WeaponGemInstallFailure failure), Is.False);

            Assert.That(failure, Is.Not.EqualTo(WeaponGemInstallFailure.None));
            Assert.That(result, Is.SameAs(full));
            Assert.That(result.Imbue, Is.EqualTo(FireImbue));
        }

        // ---- Raid admission ----------------------------------------------------------------------------------------------

        [Test]
        public void TheRaidTransportAcceptsAnImbuedPiece_OfEveryShape()
        {
            var weapon = new EquipmentInstance(PieceId, Weapon(0, FireImbue));
            var armor = new EquipmentInstance(OtherPieceId, null, 1, default, IceImbue, GemSocketPieceKind.Chest);

            Assert.That(weapon.TryValidateRaidTransport(out string weaponError), Is.True, weaponError);
            Assert.That(armor.TryValidateRaidTransport(out string armorError), Is.True, armorError);
        }

        [Test]
        public void ThePiecesWithoutAnImbuing_StillPassTheRaidAdmissionGate()
        {
            Assert.That(new EquipmentInstance(PieceId, Weapon(2)).TryValidateRaidTransport(out string error), Is.True, error);
            Assert.That(new EquipmentInstance(OtherPieceId, null, 2).TryValidateRaidTransport(out error), Is.True, error);
        }
    }
}
#endif
