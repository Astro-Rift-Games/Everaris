#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Linq;
using System.Threading.Tasks;
using Grimhold.Backend;
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// US-95 / TASK-369 T7 (S12, M8 of the unit): the Blacksmith imbuing session lists an imbuable necklace wherever other pieces are
    /// listed (equipped, Inventory, Stash), previews it with the defensive (non-weapon) copy and the fixed cost and value, freezes the
    /// same request shape as for any equipped or carried piece and applies the authoritative result. Uses the fixture of
    /// <see cref="TownGemImbueSessionTests"/>, to which a necklace of each location is added.
    /// </summary>
    public sealed class TownGemImbueNecklaceTests
    {
        private const int InventoryNecklaceSlot = 12;
        private const int StashNecklaceSlot = 22;
        private ImbueFixture _fx;

        [SetUp]
        public void SetUp()
        {
            _fx = new ImbueFixture();
            _fx.Mutate(snapshot =>
            {
                snapshot.PreparedEquipment = snapshot.PreparedEquipment.With(EquipmentSlot.Necklace, new LootId("vitality_necklace"), Necklace(0x201, default));
                snapshot.Loadout.Add(new StashItem(new LootId("arcane_necklace"), 1, InventoryNecklaceSlot, Necklace(0x202, default)));
                snapshot.Stash.Add(new StashItem(new LootId("mystic_necklace"), 1, StashNecklaceSlot, Necklace(0x203, new EquipmentImbue(ImbueElement.Ice))));
            });
        }

        [TearDown]
        public void TearDown() => _fx.Dispose();

        private static EquipmentInstance Necklace(int n, EquipmentImbue imbue) =>
            new(ImbueFixture.Hex(n), null, 0, default, imbue, imbue.IsPresent ? GemSocketPieceKind.Necklace : null);

        // ---- the targets -------------------------------------------------------------------------------------------------------

        [Test]
        public void Targets_ListTheEquippedTheInventoryAndTheStashedNecklace_InThatOrder_WithTheNecklaceKind()
        {
            var necklaces = _fx.Session.Targets().Where(target => target.Kind == GemSocketPieceKind.Necklace).ToArray();

            Assert.That(necklaces.Select(target => (target.LootId.Value, target.Location)), Is.EqualTo(new[]
            {
                ("vitality_necklace", GemPieceOperationRules.PieceLocation.Equipped),
                ("arcane_necklace", GemPieceOperationRules.PieceLocation.Inventory),
                ("mystic_necklace", GemPieceOperationRules.PieceLocation.Stash)
            }));
            Assert.That(necklaces[0].EquipmentSlot, Is.EqualTo(EquipmentSlot.Necklace));
            Assert.That(necklaces[1].Slot, Is.EqualTo(InventoryNecklaceSlot));
            Assert.That(necklaces[2].Slot, Is.EqualTo(StashNecklaceSlot));
            Assert.That(_fx.Session.Targets().Select(target => target.LootId.Value), Has.None.EqualTo("training_dagger"), "training weapons stay out");
            _fx.AssertUnchanged();
        }

        [Test]
        public void ANecklaceWithoutABackendIdentity_IsNotListed()
        {
            _fx.Mutate(snapshot => snapshot.Loadout.Add(new StashItem(new LootId("endurance_necklace"), 1, 15, new EquipmentInstance(null))));

            Assert.That(_fx.Session.Targets().Select(target => target.LootId.Value), Has.None.EqualTo("endurance_necklace"));
        }

        // ---- the preview ---------------------------------------------------------------------------------------------------------

        [TestCase("vitality_necklace", -1)]
        [TestCase("arcane_necklace", InventoryNecklaceSlot)]
        [TestCase("mystic_necklace", StashNecklaceSlot)]
        public void Preview_ANecklaceAndAnElementalGem_IsDefensive_WithTheFixedGoldAndTheFixedValue(string loot, int slot)
        {
            var preview = _fx.Session.Preview(_fx.Piece(loot, slot), _fx.Gem(ImbueFixture.FireGem));

            Assert.That(preview.Reason, Is.EqualTo(GemImbuingRules.Reason.None));
            Assert.That(preview.CanConfirm, Is.True);
            Assert.That(preview.IsWeapon, Is.False, "A necklace gives resistance, not damage: the defensive copy.");
            Assert.That(preview.Result, Is.EqualTo(new EquipmentImbue(ImbueElement.Fire)));
            Assert.That(preview.GoldCost, Is.EqualTo(350));
            Assert.That(preview.Rules.ObjectValue, Is.EqualTo(180));
            Assert.That(preview.Gold, Is.EqualTo(500));
            Assert.That(preview.ShowsResult, Is.True);
            _fx.AssertUnchanged();
        }

        [Test]
        public void Preview_AnImbuedNecklace_ReportsTheReplacementAtTheSameCostAndValue()
        {
            var preview = _fx.Session.Preview(_fx.Piece("mystic_necklace", StashNecklaceSlot), _fx.Gem(ImbueFixture.FireGem));

            Assert.That(preview.ReplacesExisting, Is.True);
            Assert.That(preview.Replaced, Is.EqualTo(new EquipmentImbue(ImbueElement.Ice)));
            Assert.That(preview.GoldCost, Is.EqualTo(350));
            Assert.That(preview.Rules.ObjectValue, Is.EqualTo(180), "A replacement never accumulates.");
        }

        [Test]
        public void Preview_WithoutEnoughGold_ShowsTheResultAndWhatIsMissing_ForANecklace()
        {
            _fx.SetCurrency(100);

            var preview = _fx.Session.Preview(_fx.Piece("vitality_necklace", -1), _fx.Gem(ImbueFixture.FireGem));

            Assert.That(preview.Reason, Is.EqualTo(GemImbuingRules.Reason.InsufficientGold));
            Assert.That(preview.CanConfirm, Is.False);
            Assert.That(preview.MissingGold, Is.EqualTo(250));
            Assert.That(preview.ShowsResult, Is.True);
        }

        [Test]
        public void Preview_ANecklaceOnAnOlderInventorySchema_RequiresMigration()
        {
            _fx.SetSchema(5);

            var preview = _fx.Session.Preview(_fx.Piece("vitality_necklace", -1), _fx.Gem(ImbueFixture.FireGem));

            Assert.That(preview.Reason, Is.EqualTo(GemImbuingRules.Reason.MigrationRequired));
        }

        // ---- the request ---------------------------------------------------------------------------------------------------------

        [TestCase("vitality_necklace", -1, InventoryList.Loadout, true)]
        [TestCase("arcane_necklace", InventoryNecklaceSlot, InventoryList.Loadout, false)]
        [TestCase("mystic_necklace", StashNecklaceSlot, InventoryList.Stash, false)]
        public void Begin_FreezesTheExactRequest_ForANecklaceInEveryLocation(string loot, int slot, InventoryList list, bool equipped)
        {
            var piece = _fx.Piece(loot, slot);
            var gem = _fx.Gem(ImbueFixture.IceGem);
            _fx.Session.SelectPiece(piece);
            _fx.Session.SelectGem(gem);

            Assert.That(_fx.Session.Begin(), Is.True, _fx.Session.Message);

            var request = _fx.Session.Request;
            Assert.That(request.instanceId, Is.EqualTo(piece.Instance.InstanceId));
            Assert.That(request.equipped, Is.EqualTo(equipped));
            if (equipped) Assert.That(request.equipmentSlot, Is.EqualTo(EquipmentSlot.Necklace));
            else Assert.That((request.pieceList, request.pieceSlot), Is.EqualTo((list, slot)));
            Assert.That((request.gem.list, request.gem.lootId, request.gem.instanceId), Is.EqualTo((InventoryList.Loadout, ImbueFixture.IceGem, gem.InstanceId)));
            Assert.That(_fx.Remote.ImbueCalls, Is.Zero, "the preview sends nothing");
            _fx.AssertUnchanged();
        }

        // ---- the confirmation ----------------------------------------------------------------------------------------------------

        [Test]
        public async Task Confirm_OnTheEquippedNecklace_TakesTheImbuedInstanceFromThePreparedEquipment_WithoutAnUpgradeLevel()
        {
            var necklace = _fx.Piece("vitality_necklace", -1);
            _fx.Session.SelectPiece(necklace);
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.IceGem));
            _fx.Session.Begin();
            var imbued = necklace.Instance.WithImbue(new EquipmentImbue(ImbueElement.Ice), GemSocketPieceKind.Necklace);
            var prepared = default(PreparedEquipmentLoadout).With(EquipmentSlot.Necklace, necklace.LootId, imbued);
            _fx.Remote.Replies.Enqueue(ImbueRemote.Reply.Success(_fx.Result(
                loadout: _fx.Store.GetLoadout().Where(i => i.Slot != ImbueFixture.IceGemSlot), stash: _fx.Store.GetStash(),
                revision: 8, currency: 150, prepared: PreparedEquipmentData.FromLoadout(prepared))));

            await _fx.Session.ConfirmAsync();

            EquipmentInstance stored = _fx.Store.GetPreparedEquipment().GetInstance(EquipmentSlot.Necklace);
            Assert.That(stored, Is.Not.Null);
            Assert.That(stored.Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Ice)));
            Assert.That(stored.InstanceId, Is.EqualTo(necklace.Instance.InstanceId), "the necklace keeps its identity");
            Assert.That(stored.ArmorUpgradeLevel, Is.Zero);
            Assert.That(_fx.Store.GetCurrency(), Is.EqualTo(150));
            Assert.That(_fx.Store.RemoteRevision, Is.EqualTo(8));
            Assert.That(_fx.Session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Success));
        }

        [Test]
        public async Task Confirm_OnAStashedNecklace_ReplacesTheImbuing_AndKeepsTheIdentity()
        {
            var necklace = _fx.Piece("mystic_necklace", StashNecklaceSlot);
            _fx.Session.SelectPiece(necklace);
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.FireGem));
            _fx.Session.Begin();
            var replaced = new StashItem(necklace.LootId, 1, StashNecklaceSlot, necklace.Instance.WithImbue(new EquipmentImbue(ImbueElement.Fire), GemSocketPieceKind.Necklace));
            _fx.Remote.Replies.Enqueue(ImbueRemote.Reply.Success(_fx.Result(
                loadout: _fx.Store.GetLoadout().Where(i => i.Slot != ImbueFixture.FireGemSlot),
                stash: _fx.Store.GetStash().Where(i => i.Slot != StashNecklaceSlot).Append(replaced), revision: 8, currency: 150)));

            await _fx.Session.ConfirmAsync();

            StashItem stored = _fx.Store.GetStash().Single(i => i.Slot == StashNecklaceSlot);
            Assert.That(stored.Instance.Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Fire)));
            Assert.That(stored.Instance.InstanceId, Is.EqualTo(necklace.Instance.InstanceId));
            Assert.That(stored.Instance.PieceKind, Is.EqualTo(GemSocketPieceKind.Necklace));
            Assert.That(_fx.Store.GetCurrency(), Is.EqualTo(150));
        }
    }
}
#endif
