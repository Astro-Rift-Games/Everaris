#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using Fusion;
using NUnit.Framework;
using UnityEditor;
using Assert = NUnit.Framework.Assert;

/// <summary>
/// TASK-350 S5 consequence for the Dungeon Altar (TASK-349): the sacrifice is measured by the instance ObjectValue, which now includes
/// the installed gems. A backpack piece whose gems lift its value over the threshold of the socket being unlocked is accepted, and the
/// panel session lists exactly the value the rule uses, because both read <see cref="NpcUpgradeRules.TryGetInstanceObjectValue"/>.
/// The target is a Chest with no sockets, so the unlock is socket 1 and the threshold is the first row of the Doc 25 section 7 table.
/// </summary>
public sealed class GemEconomyAltarTests
{
    private const string Piece = "heavy_armor_breastplate";
    private const int TargetSlot = 0;
    private const int BareSlot = 1;
    private const int GemmedSlot = 2;

    private LootDefinitionCatalog _catalog;
    private readonly LootInventorySlot[] _slots = new LootInventorySlot[LootInventoryRules.PhysicalSlotCount];
    private readonly EquipmentUnitNetworkData[] _records = new EquipmentUnitNetworkData[LootInventoryRules.PhysicalSlotCount];

    [OneTimeSetUp]
    public void LoadCatalog() => _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
        "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

    [SetUp]
    public void SetUp()
    {
        System.Array.Clear(_slots, 0, _slots.Length);
        System.Array.Clear(_records, 0, _records.Length);
        Put(TargetSlot, Piece, Chest(sockets: 0));
        Put(BareSlot, Piece, Chest(sockets: 1));
        Put(GemmedSlot, Piece, Chest(sockets: 1, Gem(GemType.Fortitude, GemSize.Gem)));
    }

    private LootDefinition Def(string id)
    {
        Assert.That(_catalog.TryGet(id, out LootDefinition definition), Is.True, id);
        return definition;
    }

    private static WeaponGemSocket Gem(GemType type, GemSize size)
    {
        Assert.That(GemCatalogRules.TryGetEntry(type, size, out GemCatalogEntry entry), Is.True);
        Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId(entry.Id), out WeaponGemSocket socket, out string error), Is.True, error);
        return socket;
    }

    private EquipmentUnitNetworkData Chest(int sockets, params WeaponGemSocket[] gems)
    {
        var list = new List<WeaponGemSocket>(gems);
        while (list.Count < sockets) list.Add(default);
        Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, list, out GemSocketSet set, out string error), Is.True, error);
        Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Chest, set, 0, _catalog, out EquipmentUnitNetworkData record,
            out error), Is.True, error);
        return record;
    }

    private void Put(int slot, string id, EquipmentUnitNetworkData record = default, int quantity = 1)
    {
        Assert.That(_catalog.TryGetIndex(new LootId(id), out int index), Is.True, id);
        Assert.That(LootInventorySlot.TryCreate(index, quantity, RaidLootOrigin.Dungeon, out _slots[slot]), Is.True);
        _records[slot] = record;
    }

    private SocketAltarFailure Evaluate(int sacrificeSlot) =>
        SocketAltarRules.Evaluate(_slots, _records, SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Sacrifice, sacrificeSlot),
            _catalog).Failure;

    [Test]
    public void ThePremise_TheGemLiftsAPieceOverTheFirstThreshold()
    {
        Assert.That(SocketAltarRules.TryGetCost(1, out SocketAltarCost cost), Is.True);
        int bare = Def(Piece).ObjectValue;
        Assert.That(bare, Is.LessThan(cost.MinimumSacrificeValue), "a plain breastplate is not enough for socket 1");
        Assert.That(bare + 180, Is.GreaterThanOrEqualTo(cost.MinimumSacrificeValue), "the same breastplate with a Gema is");
    }

    [Test]
    public void ABackpackPieceWhoseInstalledGemsLiftItOverTheThreshold_IsAcceptedAsSacrifice()
    {
        Assert.That(Evaluate(BareSlot), Is.EqualTo(SocketAltarFailure.InsufficientSacrificeValue));
        Assert.That(Evaluate(GemmedSlot), Is.EqualTo(SocketAltarFailure.None));
    }

    [Test]
    public void TryApply_ConsumesTheGemmedSacrificeAndUnlocksTheSocket()
    {
        SocketAltarFailure failure = SocketAltarRules.TryApply(_slots, _records,
            SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Sacrifice, GemmedSlot), _catalog, out _);

        Assert.That(failure, Is.EqualTo(SocketAltarFailure.None));
        Assert.That(_slots[GemmedSlot].IsValid, Is.False, "the sacrificed piece is destroyed whole, gems included");
        Assert.That(GemInstallSocketCounter.TryCount(_records[TargetSlot], Def(Piece), _catalog, out _, out int sockets), Is.True);
        Assert.That(sockets, Is.EqualTo(1));
    }

    [Test]
    public void ThePanelSession_ListsTheValueTheRuleUses_AndOffersTheGemmedPieceAsSelectable()
    {
        var session = new SocketAltarSession(new Backpack(_catalog, _slots, _records), new Equipment());
        try
        {
            session.Open(new Altar());
            int target = session.Targets.ToList().FindIndex(t => !t.IsEquipped && t.BackpackSlot == TargetSlot);
            Assert.That(target, Is.GreaterThanOrEqualTo(0));
            session.SelectTarget(target);
            session.SelectPayment(SocketAltarPaymentKind.Sacrifice);

            SocketAltarSacrificeOption bare = session.Sacrifices.Single(o => o.Slot == BareSlot);
            SocketAltarSacrificeOption gemmed = session.Sacrifices.Single(o => o.Slot == GemmedSlot);

            Assert.That(gemmed.Value, Is.EqualTo(Def(Piece).ObjectValue + 180), "the session shows the value with the gem");
            Assert.That(bare.Value, Is.EqualTo(Def(Piece).ObjectValue));
            foreach (SocketAltarSacrificeOption option in session.Sacrifices)
            {
                Assert.That(NpcUpgradeRules.TryGetInstanceObjectValue(Def(Piece), _records[option.Slot], _catalog, out int ruleValue), Is.True);
                Assert.That(option.Value, Is.EqualTo(ruleValue), $"slot {option.Slot}");
                Assert.That(option.IsSelectable, Is.EqualTo(Evaluate(option.Slot) == SocketAltarFailure.None), $"slot {option.Slot}");
            }

            Assert.That(gemmed.IsSelectable, Is.True);
            Assert.That(bare.IsSelectable, Is.False);
            Assert.That(bare.UnavailableReason, Is.EqualTo(SocketAltarText.InsufficientValueReason));
        }
        finally
        {
            session.Dispose();
        }
    }

    // ---- the three ports of the session ------------------------------------------------------------------------------------------

    private sealed class Backpack : ISocketAltarBackpack
    {
        private readonly LootInventorySlot[] _slots;
        private readonly EquipmentUnitNetworkData[] _records;

        public Backpack(LootDefinitionCatalog catalog, LootInventorySlot[] slots, EquipmentUnitNetworkData[] records)
        {
            Catalog = catalog;
            _slots = slots;
            _records = records;
        }

        public LootDefinitionCatalog Catalog { get; }
        public int Revision => 1;

        public bool TryGetSlot(int slot, out LootInventorySlot inventory, out EquipmentUnitNetworkData record)
        {
            inventory = default;
            record = default;
            if (slot < 0 || slot >= _slots.Length) return false;
            inventory = _slots[slot];
            record = _records[slot];
            return true;
        }
    }

    private sealed class Equipment : ISocketAltarEquipment
    {
        public int Revision => 1;

        public bool TryGetSlotDefinition(EquipmentSlot slot, out LootDefinition definition)
        {
            definition = null;
            return false;
        }

        public bool TryGetSlotRecord(EquipmentSlot slot, out EquipmentUnitNetworkData record)
        {
            record = default;
            return EquipmentSlotRules.IsEquipmentSlot(slot);
        }
    }

    private sealed class Altar : ISocketAltarEndpoint
    {
        public PlayerRef LocalPlayer { get; } = PlayerRef.FromIndex(1);
        public bool IsSpent => false;
        public bool IsReserved => false;
        public bool IsReservedByLocalPlayer => false;
        public float RitualProgress => 0f;
        public bool TryRequestRitual(in SocketAltarRitualRequest request) => true;
        public bool TryCancelRitual() => true;
    }
}
#endif
