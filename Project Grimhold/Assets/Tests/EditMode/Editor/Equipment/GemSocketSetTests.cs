#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Equipment
{
    /// <summary>TASK-344 T3b (S1): one reusable socket collection sized up to the piece maximum (Doc 25 section 6).</summary>
    public sealed class GemSocketSetTests
    {
        private readonly List<Object> _createdObjects = new();

        [TearDown]
        public void TearDown()
        {
            for (int index = _createdObjects.Count - 1; index >= 0; index--) Object.DestroyImmediate(_createdObjects[index]);
            _createdObjects.Clear();
        }

        [TestCase(GemSocketPieceKind.Weapon)]
        [TestCase(GemSocketPieceKind.Shield)]
        [TestCase(GemSocketPieceKind.Chest)]
        [TestCase(GemSocketPieceKind.Gloves)]
        [TestCase(GemSocketPieceKind.Helmet)]
        [TestCase(GemSocketPieceKind.Boots)]
        public void TryCreate_UpToThePieceMaximum_Succeeds_AndOneMoreIsRejected(GemSocketPieceKind kind)
        {
            int max = GemSocketRules.MaxSockets(kind);

            Assert.That(GemSocketSet.TryCreate(kind, max, out GemSocketSet set, out string error), Is.True, error);
            Assert.That(set.Count, Is.EqualTo(max));
            Assert.That(set.Kind, Is.EqualTo(kind));
            Assert.That(set.TryGetSocket(max - 1, out _), Is.True);
            Assert.That(set.TryGetSocket(max, out _), Is.False);

            Assert.That(GemSocketSet.TryCreate(kind, max + 1, out GemSocketSet rejected, out string rejection), Is.False);
            Assert.That(rejection, Is.Not.Empty);
            Assert.That(rejected.Count, Is.EqualTo(0));
        }

        [Test]
        public void TryCreate_NegativeCount_IsRejected()
        {
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, -1, out _, out string error), Is.False);
            Assert.That(error, Is.Not.Empty);
        }

        [Test]
        public void AbsoluteMaxCount_IsTheLargestPieceMaximum()
        {
            int largest = System.Enum.GetValues(typeof(GemSocketPieceKind)).Cast<GemSocketPieceKind>().Max(GemSocketRules.MaxSockets);

            Assert.That(GemSocketSet.AbsoluteMaxCount, Is.EqualTo(largest));
        }

        [Test]
        public void TryCreate_WithSockets_RejectsMoreSocketsThanThePieceHolds()
        {
            var sockets = new List<WeaponGemSocket> { default, default };

            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Helmet, sockets, out _, out _), Is.False);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Boots, sockets, out GemSocketSet boots, out string error), Is.True, error);
            Assert.That(boots.Count, Is.EqualTo(2));
        }

        [Test]
        public void TryInstall_FillsTheLowestEmptySocket_InOrder_UpToFourOnAWeapon()
        {
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, 4, out GemSocketSet set, out _), Is.True);
            string[] ids = { "GEM_A", "GEM_B", "GEM_C", "GEM_D" };

            foreach (string id in ids)
            {
                Assert.That(set.TryInstall(CreateGem(id), default, out GemSocketSet next, out WeaponGemInstallFailure failure), Is.True);
                Assert.That(failure, Is.EqualTo(WeaponGemInstallFailure.None));
                set = next;
            }

            for (int index = 0; index < ids.Length; index++)
            {
                Assert.That(set.TryGetSocket(index, out WeaponGemSocket socket), Is.True);
                Assert.That(socket.GemLootId.Value, Is.EqualTo(ids[index]));
            }
            Assert.That(set.TryValidate(out string error), Is.True, error);
        }

        [Test]
        public void TryInstall_ReusesAnEmptyGap_BeforeLaterSockets()
        {
            WeaponGemSocket last = Occupied("GEM_LAST");
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, new WeaponGemSocket[] { default, default, last }, out GemSocketSet set, out _), Is.True);

            Assert.That(set.TryInstall(CreateGem("GEM_NEW"), default, out GemSocketSet installed, out _), Is.True);

            installed.TryGetSocket(0, out WeaponGemSocket first);
            Assert.That(first.GemLootId.Value, Is.EqualTo("GEM_NEW"));
        }

        [Test]
        public void TryInstall_WhenFull_IsRejected_AndLeavesTheSetUnchanged()
        {
            GemSocketSet.TryCreate(GemSocketPieceKind.Helmet, new[] { Occupied("GEM_A") }, out GemSocketSet full, out _);

            Assert.That(full.TryInstall(CreateGem("GEM_B"), default, out GemSocketSet result, out WeaponGemInstallFailure failure), Is.False);

            Assert.That(failure, Is.EqualTo(WeaponGemInstallFailure.NoEmptyGemSocket));
            Assert.That(result, Is.EqualTo(full));
        }

        [Test]
        public void TryInstall_WithoutSockets_IsRejectedAsNoGemSockets()
        {
            GemSocketSet.TryCreate(GemSocketPieceKind.Gloves, 0, out GemSocketSet none, out _);

            Assert.That(none.TryInstall(CreateGem("GEM_A"), default, out _, out WeaponGemInstallFailure failure), Is.False);

            Assert.That(failure, Is.EqualTo(WeaponGemInstallFailure.NoGemSockets));
        }

        [Test]
        public void TryInstall_NonGem_IsRejectedAsNotAGem()
        {
            GemSocketSet.TryCreate(GemSocketPieceKind.Gloves, 2, out GemSocketSet set, out _);

            Assert.That(set.TryInstall(null, default, out GemSocketSet result, out WeaponGemInstallFailure failure), Is.False);

            Assert.That(failure, Is.EqualTo(WeaponGemInstallFailure.NotAGem));
            Assert.That(result, Is.EqualTo(set));
        }

        [Test]
        public void TryInstall_DoesNotMutateTheOriginalSet()
        {
            GemSocketSet.TryCreate(GemSocketPieceKind.Boots, 2, out GemSocketSet original, out _);

            original.TryInstall(CreateGem("GEM_A"), default, out GemSocketSet installed, out _);

            original.TryGetSocket(0, out WeaponGemSocket socket);
            Assert.That(socket.IsOccupied, Is.False);
            Assert.That(installed, Is.Not.EqualTo(original));
        }

        [Test]
        public void TryInstall_KeepsTheGemInstanceIdentity()
        {
            GemInstance.TryCreate("2123456789abcdef01234567", GemOrigin.Dungeon, GemType.Mana, out GemInstance unit, out _);
            GemSocketSet.TryCreate(GemSocketPieceKind.Shield, 1, out GemSocketSet set, out _);

            set.TryInstall(CreateGem("GEM_FORTITUDE_PERFECT", GemType.Fortitude, GemSize.Perfect), unit, out GemSocketSet installed, out _);

            installed.TryGetSocket(0, out WeaponGemSocket socket);
            Assert.That(socket.Instance, Is.EqualTo(unit));
        }

        [Test]
        public void TryValidate_RejectsAGemBeyondTheLastSocket()
        {
            GemSocketSet set = GemSocketSet.CreateUnchecked(GemSocketPieceKind.Weapon, 1, default, Occupied("GEM_A"), default, default, default);

            Assert.That(set.TryValidate(out string error), Is.False);
            Assert.That(error, Is.Not.Empty);
        }

        [Test]
        public void Equality_ComparesKindCountAndEverySocket()
        {
            GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, 2, out GemSocketSet a, out _);
            GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, 2, out GemSocketSet b, out _);
            GemSocketSet.TryCreate(GemSocketPieceKind.Shield, 2, out GemSocketSet shield, out _);
            GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, 3, out GemSocketSet three, out _);
            a.TryInstall(CreateGem("GEM_A"), default, out GemSocketSet withGem, out _);

            Assert.That(a, Is.EqualTo(b));
            Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));
            Assert.That(a, Is.Not.EqualTo(shield));
            Assert.That(a, Is.Not.EqualTo(three));
            Assert.That(a, Is.Not.EqualTo(withGem));
        }

        private static WeaponGemSocket Occupied(string id)
        {
            Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId(id), out WeaponGemSocket socket, out string error), Is.True, error);
            return socket;
        }

        private LootDefinition CreateGem(string id, GemType type = GemType.Fortitude, GemSize size = GemSize.Fragment)
        {
            GemDefinition gem = GemTestFactory.CreateDefinition(type, size);
            _createdObjects.Add(gem);
            LootDefinition loot = GemTestFactory.CreateLoot(id, id, gem);
            _createdObjects.Add(loot);
            return loot;
        }
    }
}
#endif
