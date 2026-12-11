#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Grimhold.Backend;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

/// <summary>
/// TASK-344 T4b (S3, S6): the NPC unlocks the next gem socket of any piece (Doc 25 sections 6 and 12). Previews go through
/// the public rules; the request, confirmation and cancellation go through the Town upgrade session.
/// </summary>
public sealed class NpcSocketUnlockTests
{
    private const string UnlockWrongMerchantMessage = "Este mercader no desbloquea ranuras: las desbloquea el Herrero.";
    private const string AltarMessage = "Las demás ranuras se desbloquean en el Altar de la Dungeon.";
    private const string MigrationMessage = "Tu inventario usa una versión antigua y no admite esta operación. Avisa al equipo.";
    private const string ShieldInstanceId = "423456789012345678901234";
    private const string GlovesInstanceId = "523456789012345678901234";
    private const string RapierInstanceId = "623456789012345678901234";

    private LootDefinitionCatalog _catalog;

    [OneTimeSetUp]
    public void LoadCatalog() => _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
        "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

    private LootDefinition Def(string id)
    {
        Assert.That(_catalog.TryGet(id, out var definition), Is.True, id);
        return definition;
    }

    private NpcUpgradePreview Preview(TownMerchantType merchant, string id, int sockets, int gold, int schema = 5)
    {
        var subject = new NpcUpgradeSubject(Def(id), null, 0, sockets, schema);
        return NpcUpgradeRules.Preview(merchant, NpcUpgradeOperation.UnlockSocket, subject, gold,
            new Dictionary<string, int>(), new Dictionary<string, int>());
    }

    [TestCase(TownMerchantType.Blacksmith, "rapier", 0, 100)]
    [TestCase(TownMerchantType.Blacksmith, "rapier", 1, 250)]
    [TestCase(TownMerchantType.Blacksmith, "magic_wand", 0, 100)]
    [TestCase(TownMerchantType.Blacksmith, "magic_wand", 1, 250)]
    [TestCase(TownMerchantType.Blacksmith, "magic_sword", 0, 100)]
    [TestCase(TownMerchantType.Blacksmith, "magic_staff", 1, 250)]
    [TestCase(TownMerchantType.Blacksmith, "zweihander", 0, 100)]
    [TestCase(TownMerchantType.Blacksmith, "shield", 0, 100)]
    [TestCase(TownMerchantType.Blacksmith, "shield", 1, 250)]
    [TestCase(TownMerchantType.Blacksmith, "heavy_armor_breastplate", 0, 100)]
    [TestCase(TownMerchantType.Blacksmith, "heavy_armor_breastplate", 1, 250)]
    [TestCase(TownMerchantType.Blacksmith, "heavy_armor_gauntlets", 0, 100)]
    [TestCase(TownMerchantType.Blacksmith, "heavy_armor_leg_plate", 0, 100)]
    public void Unlock_NextSocket_CostsOnlyGoldAndProjectsOneMoreSocket(TownMerchantType merchant, string id, int sockets, int gold)
    {
        var preview = Preview(merchant, id, sockets, gold);

        Assert.That(preview.BlockReason, Is.EqualTo(NpcUpgradeBlockReason.None), NpcUpgradeMessages.For(preview));
        Assert.That(preview.CanConfirm, Is.True);
        Assert.That(preview.GoldRequired, Is.EqualTo(gold), "the exact gold is enough");
        Assert.That(preview.CurrentSocketCount, Is.EqualTo(sockets));
        Assert.That(preview.ProjectedSocketCount, Is.EqualTo(sockets + 1));
        Assert.That(preview.Materials, Is.Empty, "no additional materials (Doc 25 section 6)");
    }

    [TestCase("heavy_armor_helmet", 0)]
    [TestCase("heavy_armor_gauntlets", 1)]
    [TestCase("heavy_armor_leg_plate", 1)]
    [TestCase("rapier", 2)]
    [TestCase("rapier", 3)]
    [TestCase("magic_wand", 2)]
    [TestCase("magic_wand", 3)]
    [TestCase("shield", 2)]
    [TestCase("heavy_armor_breastplate", 2)]
    [TestCase("heavy_armor_breastplate", 4)]
    public void Unlock_BeyondWhatTheNpcUnlocks_IsBlockedWithTheAltarMessage(string id, int sockets)
    {
        var preview = Preview(TownMerchantType.Blacksmith, id, sockets, 9999);

        Assert.That(preview.CanConfirm, Is.False);
        Assert.That(preview.BlockReason, Is.EqualTo(NpcUpgradeBlockReason.LimitReached));
        Assert.That(NpcUpgradeMessages.For(preview), Is.EqualTo(AltarMessage));
        Assert.That(preview.ProjectedSocketCount, Is.EqualTo(sockets), "nothing to project at the limit");
        Assert.That(preview.Materials, Is.Empty);
    }

    [TestCase(TownMerchantType.Arcanist, "rapier")]
    [TestCase(TownMerchantType.Arcanist, "magic_wand")]
    [TestCase(TownMerchantType.Arcanist, "magic_sword")]
    [TestCase(TownMerchantType.General, "magic_wand")]
    [TestCase(TownMerchantType.Arcanist, "shield")]
    [TestCase(TownMerchantType.Arcanist, "heavy_armor_gauntlets")]
    public void Unlock_AtTheWrongMerchant_IsBlocked(TownMerchantType merchant, string id)
    {
        var preview = Preview(merchant, id, 0, 9999);

        Assert.That(preview.CanConfirm, Is.False);
        Assert.That(preview.BlockReason, Is.EqualTo(NpcUpgradeBlockReason.WrongMerchant));
        Assert.That(NpcUpgradeMessages.For(preview), Is.EqualTo(UnlockWrongMerchantMessage));
        Assert.That(NpcUpgradeMessages.For(preview), Does.Not.Contain("Arcanista"), "no text routes the unlock to the Arcanist");
        Assert.That(NpcUpgradeMessages.For(preview), Does.Not.Contain("mágicas"), "no text says the Blacksmith skips magic weapons");
    }

    // Backend precedence: eligibility, Helmet limit, merchant, schema, NPC limit, gold (ItemUpgrades.js unlock_socket).
    [TestCase(TownMerchantType.Arcanist, "rapier", 2)]
    [TestCase(TownMerchantType.Arcanist, "shield", 2)]
    [TestCase(TownMerchantType.Arcanist, "heavy_armor_breastplate", 2)]
    [TestCase(TownMerchantType.Arcanist, "heavy_armor_gauntlets", 1)]
    [TestCase(TownMerchantType.Arcanist, "magic_wand", 2)]
    public void Unlock_AtTheWrongMerchant_ReportsTheMerchantBeforeTheNpcLimit(TownMerchantType merchant, string id, int sockets)
    {
        var preview = Preview(merchant, id, sockets, 9999);

        Assert.That(preview.BlockReason, Is.EqualTo(NpcUpgradeBlockReason.WrongMerchant));
        Assert.That(NpcUpgradeMessages.For(preview), Is.EqualTo(UnlockWrongMerchantMessage));
    }

    [Test]
    public void Unlock_MagicWeaponAtTwoSocketsAtTheBlacksmith_IsTheNpcLimit()
    {
        var preview = Preview(TownMerchantType.Blacksmith, "magic_wand", 2, 9999);

        Assert.That(preview.BlockReason, Is.EqualTo(NpcUpgradeBlockReason.LimitReached));
        Assert.That(NpcUpgradeMessages.For(preview), Is.EqualTo(AltarMessage));
    }

    [TestCase(TownMerchantType.Arcanist)]
    [TestCase(TownMerchantType.Blacksmith)]
    public void Unlock_Helmet_ReportsTheLimitBeforeTheMerchant(TownMerchantType merchant)
    {
        var preview = Preview(merchant, "heavy_armor_helmet", 0, 9999);

        Assert.That(preview.BlockReason, Is.EqualTo(NpcUpgradeBlockReason.LimitReached));
        Assert.That(NpcUpgradeMessages.For(preview), Is.EqualTo(AltarMessage));
    }

    [TestCase("shield", 0, 99, "Oro insuficiente: se requieren 100 Oro y tienes 99 Oro.")]
    [TestCase("shield", 1, 249, "Oro insuficiente: se requieren 250 Oro y tienes 249 Oro.")]
    [TestCase("magic_wand", 0, 99, "Oro insuficiente: se requieren 100 Oro y tienes 99 Oro.")]
    [TestCase("magic_wand", 1, 249, "Oro insuficiente: se requieren 250 Oro y tienes 249 Oro.")]
    public void Unlock_WithoutEnoughGold_IsBlockedWithTheExactAmounts(string id, int sockets, int gold, string message)
    {
        var preview = Preview(TownMerchantType.Blacksmith, id, sockets, gold);

        Assert.That(preview.BlockReason, Is.EqualTo(NpcUpgradeBlockReason.InsufficientGold));
        Assert.That(NpcUpgradeMessages.For(preview), Is.EqualTo(message));
    }

    [TestCase("shield", 4)]
    [TestCase("heavy_armor_breastplate", 4)]
    [TestCase("heavy_armor_gauntlets", 4)]
    [TestCase("heavy_armor_leg_plate", 4)]
    [TestCase("heavy_armor_helmet", 4)]
    public void Unlock_NonWeaponBelowSchemaFive_IsBlockedAskingToSync(string id, int schema)
    {
        var preview = Preview(TownMerchantType.Blacksmith, id, 0, 9999, schema);

        Assert.That(preview.CanConfirm, Is.False);
        if (id == "heavy_armor_helmet")
        {
            Assert.That(preview.BlockReason, Is.EqualTo(NpcUpgradeBlockReason.LimitReached), "a Helmet has no NPC socket at any schema");
            return;
        }

        Assert.That(preview.BlockReason, Is.EqualTo(NpcUpgradeBlockReason.InventoryMigrationRequired));
        Assert.That(NpcUpgradeMessages.For(preview), Is.EqualTo(MigrationMessage));
        Assert.That(preview.GoldRequired, Is.EqualTo(100), "the cost is still shown so the player sees what the unlock will be");
        Assert.That(preview.ProjectedSocketCount, Is.EqualTo(1));
    }

    [Test]
    public void Unlock_WeaponBelowSchemaFive_StaysAvailable()
    {
        var preview = Preview(TownMerchantType.Blacksmith, "rapier", 0, 100, schema: 4);
        Assert.That(preview.CanConfirm, Is.True, "weapon sockets 0..2 are valid since schema 3 and 4");
    }

    [Test]
    public void Unlock_ValueRule_StaysFlatPerPiece()
    {
        var firstWeapon = Preview(TownMerchantType.Blacksmith, "rapier", 0, 100);
        Assert.That(firstWeapon.ProjectedObjectValue - firstWeapon.CurrentObjectValue, Is.EqualTo(60), "weapon: the first socket adds the flat 60");
        var secondWeapon = Preview(TownMerchantType.Blacksmith, "rapier", 1, 250);
        Assert.That(secondWeapon.ProjectedObjectValue, Is.EqualTo(secondWeapon.CurrentObjectValue), "weapon: the flat bonus is paid once");
        var shield = Preview(TownMerchantType.Blacksmith, "shield", 0, 100);
        Assert.That(shield.ProjectedObjectValue, Is.EqualTo(shield.CurrentObjectValue), "no socket value weights are defined for other pieces");
        Assert.That(shield.CurrentObjectValue, Is.EqualTo(Def("shield").ObjectValue));
    }

    [Test]
    public void OperationsFor_TheBlacksmithOffersTheUnlockOnEveryPiece()
    {
        const TownMerchantType blacksmith = TownMerchantType.Blacksmith;
        Assert.That(NpcUpgradeRules.OperationsFor(blacksmith, Def("rapier")),
            Is.EqualTo(new[] { NpcUpgradeOperation.PrimaryScaling, NpcUpgradeOperation.UnlockSocket }));
        Assert.That(NpcUpgradeRules.OperationsFor(blacksmith, Def("shield")), Is.EqualTo(new[] { NpcUpgradeOperation.UnlockSocket }));
        foreach (string id in new[] { "heavy_armor_breastplate", "heavy_armor_gauntlets", "heavy_armor_leg_plate", "heavy_armor_helmet" })
            Assert.That(NpcUpgradeRules.OperationsFor(blacksmith, Def(id)),
                Is.EqualTo(new[] { NpcUpgradeOperation.ArmorLevel, NpcUpgradeOperation.UnlockSocket }), id);
        Assert.That(NpcUpgradeRules.IsUpgradableBy(blacksmith, Def("shield")), Is.True);
        Assert.That(NpcUpgradeRules.IsUpgradableBy(TownMerchantType.Arcanist, Def("shield")), Is.False);
        Assert.That(NpcUpgradeRules.WireName(NpcUpgradeOperation.UnlockSocket), Is.EqualTo("unlock_socket"));
    }

    [TestCase("magic_wand")]
    [TestCase("magic_sword")]
    [TestCase("magic_staff")]
    public void OperationsFor_MagicWeapon_BlacksmithUnlocksSocketsOnly_ArcanistScalesOnly(string id)
    {
        Assert.That(NpcUpgradeRules.OperationsFor(TownMerchantType.Blacksmith, Def(id)),
            Is.EqualTo(new[] { NpcUpgradeOperation.UnlockSocket }), id);
        Assert.That(NpcUpgradeRules.OperationsFor(TownMerchantType.Arcanist, Def(id)),
            Is.EqualTo(new[] { NpcUpgradeOperation.PrimaryScaling }), id);
        Assert.That(NpcUpgradeRules.OperationsFor(TownMerchantType.General, Def(id)), Is.Empty, id);
        Assert.That(NpcUpgradeRules.IsUpgradableBy(TownMerchantType.Blacksmith, Def(id)), Is.True);
        Assert.That(NpcUpgradeRules.IsUpgradableBy(TownMerchantType.Arcanist, Def(id)), Is.True);
    }

    [TestCase("rapier")]
    [TestCase("heavy_armor_breastplate")]
    [TestCase("shield")]
    public void OperationsFor_TheArcanistOffersNothingOnPiecesItDoesNotScale(string id) =>
        Assert.That(NpcUpgradeRules.OperationsFor(TownMerchantType.Arcanist, Def(id)), Is.Empty, id);

    [Test]
    public void Scaling_OfAMagicWeaponAtTheBlacksmith_StaysWrongMerchant()
    {
        var preview = NpcUpgradeRules.Preview(TownMerchantType.Blacksmith, NpcUpgradeOperation.PrimaryScaling,
            new NpcUpgradeSubject(Def("magic_wand"), null, 0), 9999,
            new Dictionary<string, int> { ["RES_RUNE_FRAGMENT"] = 9 }, new Dictionary<string, int>());

        Assert.That(preview.BlockReason, Is.EqualTo(NpcUpgradeBlockReason.WrongMerchant));
        Assert.That(NpcUpgradeMessages.For(preview), Is.EqualTo("Este mercader no mejora este objeto"));
    }

    [Test]
    public void Scaling_OfAMagicWeaponAtTheArcanist_StaysAvailable()
    {
        var preview = NpcUpgradeRules.Preview(TownMerchantType.Arcanist, NpcUpgradeOperation.PrimaryScaling,
            new NpcUpgradeSubject(Def("magic_wand"), null, 0), 9999,
            new Dictionary<string, int> { ["RES_RUNE_FRAGMENT"] = 9 }, new Dictionary<string, int>());

        Assert.That(preview.BlockReason, Is.EqualTo(NpcUpgradeBlockReason.None), NpcUpgradeMessages.For(preview));
        Assert.That(preview.CanConfirm, Is.True);
    }

    [Test]
    public void FailureMessage_WrongMerchantFromAnOlderBackend_IsNeutralAndNeverBlamesAMerchant()
    {
        string message = TownUpgradeSession.FailureMessage("UPGRADE_WRONG_MERCHANT");

        Assert.That(message, Is.EqualTo(NpcUpgradeMessages.WrongMerchant));
        Assert.That(message, Does.Not.Contain("Arcanista"));
        Assert.That(message, Does.Not.Contain("mágicas"));
    }

    [Test]
    public void Unlock_ShieldCannotBeScaledOrReinforced()
    {
        foreach (var operation in new[] { NpcUpgradeOperation.PrimaryScaling, NpcUpgradeOperation.ArmorLevel })
        {
            var preview = NpcUpgradeRules.Preview(TownMerchantType.Blacksmith, operation, new NpcUpgradeSubject(Def("shield"), null, 0), 9999,
                new Dictionary<string, int>(), new Dictionary<string, int>());
            Assert.That(preview.BlockReason, Is.EqualTo(NpcUpgradeBlockReason.NotEligible), operation.ToString());
        }
    }

    [Test]
    public void Preview_NeverChangesTheExistingSocketsOrTheirGems()
    {
        Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId("GEM_FORTITUDE_FRAGMENT"), out var gem, out string gemError), Is.True, gemError);
        Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Dexterity, 1, gem, default,
            out var weapon, out string error), Is.True, error);
        var before = weapon;

        var preview = NpcUpgradeRules.Preview(TownMerchantType.Blacksmith, NpcUpgradeOperation.UnlockSocket,
            new NpcUpgradeSubject(Def("rapier"), weapon, 0), 250, new Dictionary<string, int>(), new Dictionary<string, int>());

        Assert.That(preview.CurrentSocketCount, Is.EqualTo(1));
        Assert.That(preview.ProjectedSocketCount, Is.EqualTo(2));
        Assert.That(weapon, Is.EqualTo(before));
        Assert.That(weapon.TryGetGemSocket(0, out var kept), Is.True);
        Assert.That(kept.GemLootId, Is.EqualTo(new LootId("GEM_FORTITUDE_FRAGMENT")));
    }

    [Test]
    public void ViewModel_ShowsTheSocketTransitionGoldAndNoMaterials()
    {
        var preview = Preview(TownMerchantType.Blacksmith, "shield", 1, 300);

        Assert.That(TownUpgradeViewModel.OperationLabel(NpcUpgradeOperation.UnlockSocket), Is.EqualTo("Desbloquear ranura"));
        Assert.That(TownUpgradeViewModel.PreviewLines(preview, _catalog), Is.EqualTo(new[]
        {
            "Ranuras: 1 -> 2",
            "Se desbloquea la ranura 2 por 250 Oro",
            $"Valor de objeto: {Def("shield").ObjectValue} -> {Def("shield").ObjectValue}",
            "Oro: 250 (tienes 300)"
        }));
    }

    [Test]
    public void RowTitle_CountsTheSocketsOfEveryPiece()
    {
        Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Shield, 2, out var sockets, out string error), Is.True, error);
        Assert.That(TownUpgradeViewModel.RowTitle(Def("shield"), new EquipmentInstance(ShieldInstanceId, null, 0, sockets), false),
            Is.EqualTo($"{Def("shield").DisplayName} [2 ranuras]"));
        Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, 1, out var chest, out error), Is.True, error);
        Assert.That(TownUpgradeViewModel.RowTitle(Def("heavy_armor_breastplate"), new EquipmentInstance(ShieldInstanceId, null, 2, chest), true),
            Is.EqualTo($"{Def("heavy_armor_breastplate").DisplayName} +2 [1 ranura] (Equipado)"));
    }

    [TestCase("UPGRADE_SOCKET_LIMIT")]
    [TestCase("UPGRADE_SOCKET_EXISTS")]
    public void FailureMessage_SocketLimitAndAliasCodes_ShowTheAltarMessage(string code) =>
        Assert.That(TownUpgradeSession.FailureMessage(code), Is.EqualTo(AltarMessage));

    // ---- Session: request, confirmation, cancellation (Doc 25 section 12) ----

    private ProfileId _profile;
    private InMemoryLocalProfileRepository _repository;
    private LocalProfileStore _store;
    private GameObject _services;
    private FakeRemote _remote;
    private StashTransferCoordinator _coordinator;
    private TownUpgradeSession _session;

    [TearDown]
    public void TearDown()
    {
        _session?.Dispose();
        _session = null;
        if (_services != null) UnityEngine.Object.DestroyImmediate(_services);
    }

    private void BuildSession(TownMerchantType merchant, int schema, long gold, params (string lootId, int slot, EquipmentInstance instance)[] loadout)
    {
        _profile = new ProfileId("49494949494949494949494949494949");
        _repository = new InMemoryLocalProfileRepository();
        Assert.That(_repository.Initialize(_profile, _catalog), Is.True);
        var next = _repository.Snapshot.Clone();
        next.InventorySchemaVersion = schema;
        next.RemoteRevision = 7;
        next.Currency = gold;
        foreach (var (lootId, slot, instance) in loadout) next.Loadout.Add(new StashItem(new LootId(lootId), 1, slot, instance));
        Assert.That(_repository.TrySave(next, out string error), Is.True, error);
        _store = new LocalProfileStore(_repository, _profile, _catalog);
        _services = new GameObject("Socket unlock test services");
        var stash = _services.AddComponent<InMemoryPlayerStashService>(); stash.Initialize(_store);
        var loadoutService = _services.AddComponent<InMemoryPlayerLoadoutService>(); loadoutService.Initialize(_store);
        _remote = new FakeRemote();
        _coordinator = new StashTransferCoordinator(_profile, stash, loadoutService, _remote, new FakeReconcile());
        _session = new TownUpgradeSession(_store, _coordinator, _catalog, merchant);
    }

    private static EquipmentInstance ShieldWith(int sockets)
    {
        GemSocketSet set = default;
        if (sockets > 0) Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Shield, sockets, out set, out string error), Is.True, error);
        return new EquipmentInstance(ShieldInstanceId, null, 0, set);
    }

    private TownUpgradeTarget Target(string lootId) => _session.Targets().Single(t => t.LootId.Value == lootId);

    private void AssertStoreUntouched(long gold, int loadoutCount)
    {
        Assert.That(_store.RemoteRevision, Is.EqualTo(7));
        Assert.That(_store.GetCurrency(), Is.EqualTo(gold));
        Assert.That(_store.GetLoadout().Count, Is.EqualTo(loadoutCount));
        Assert.That(_remote.Calls, Is.Zero);
    }

    [Test]
    public void Session_ShieldAppearsAtTheBlacksmithOnly_AndSelectBuildsTheUnlockRequest()
    {
        BuildSession(TownMerchantType.Blacksmith, 5, 100, ("shield", 3, ShieldWith(0)));

        var shield = Target("shield");
        Assert.That(_session.Select(shield, NpcUpgradeOperation.UnlockSocket), Is.True, _session.Message);

        Assert.That(_session.IsConfirming, Is.True);
        Assert.That(_session.SelectedPreview.GoldRequired, Is.EqualTo(100));
        Assert.That(_session.Request.operation, Is.EqualTo("unlock_socket"));
        Assert.That(_session.Request.merchant, Is.EqualTo("blacksmith"));
        Assert.That(_session.Request.instanceId, Is.EqualTo(ShieldInstanceId));
        Assert.That(_session.Request.location, Is.EqualTo(UpgradeItemRequest.LoadoutLocation));
        Assert.That(_session.Request.loadoutSlot, Is.EqualTo(3));
        Assert.That(_session.Request.expectedRevision, Is.EqualTo(7));
        AssertStoreUntouched(100, 1);

        using var arcanist = new TownUpgradeSession(_store, _coordinator, _catalog, TownMerchantType.Arcanist);
        Assert.That(arcanist.Targets(), Is.Empty);
    }

    private const string WandInstanceId = "723456789012345678901234";

    [Test]
    public void Session_MagicWeaponAtTheBlacksmith_ListsItForTheUnlockOnly_AndSelectBuildsTheUnlockRequest()
    {
        BuildSession(TownMerchantType.Blacksmith, 5, 100, ("magic_wand", 3, new EquipmentInstance(WandInstanceId)));
        var wand = Target("magic_wand");

        Assert.That(_session.Operations(wand), Is.EqualTo(new[] { NpcUpgradeOperation.UnlockSocket }));
        Assert.That(_session.Select(wand, NpcUpgradeOperation.UnlockSocket), Is.True, _session.Message);
        Assert.That(_session.SelectedPreview.GoldRequired, Is.EqualTo(100));
        Assert.That(_session.Request.merchant, Is.EqualTo("blacksmith"));
        Assert.That(_session.Request.operation, Is.EqualTo("unlock_socket"));
        Assert.That(_session.Request.instanceId, Is.EqualTo(WandInstanceId));
        Assert.That(_session.Request.loadoutSlot, Is.EqualTo(3));
        AssertStoreUntouched(100, 1);
        _session.Cancel();

        Assert.That(_session.Select(wand, NpcUpgradeOperation.PrimaryScaling), Is.False, "the Blacksmith never scales a magic weapon");
        AssertStoreUntouched(100, 1);
    }

    [Test]
    public void Session_MagicWeaponAtTheArcanist_IsListedForScalingOnly_AndTheUnlockIsRefusedWithoutSendingAnything()
    {
        BuildSession(TownMerchantType.Arcanist, 5, 1000, ("magic_wand", 3, new EquipmentInstance(WandInstanceId)));
        var wand = Target("magic_wand");

        Assert.That(_session.Operations(wand), Is.EqualTo(new[] { NpcUpgradeOperation.PrimaryScaling }));
        Assert.That(_session.Select(wand, NpcUpgradeOperation.UnlockSocket), Is.False);

        Assert.That(_session.Message, Is.EqualTo(UnlockWrongMerchantMessage));
        Assert.That(_session.IsConfirming, Is.False);
        Assert.That(_session.Request.transactionId, Is.Null);
        AssertStoreUntouched(1000, 1);
    }

    [Test]
    public async Task Session_MagicWeaponConfirmedAtTheBlacksmith_SendsTheUnlockOnce_AndARejectionLeavesTheProfileUntouched()
    {
        BuildSession(TownMerchantType.Blacksmith, 5, 100, ("magic_wand", 3, new EquipmentInstance(WandInstanceId)));
        Assert.That(_session.Select(Target("magic_wand"), NpcUpgradeOperation.UnlockSocket), Is.True, _session.Message);
        _remote.Error = new BackendError { error = "INSUFFICIENT_FUNDS" };

        var pending = _session.ConfirmAsync();
        await _session.ConfirmAsync();
        _remote.Gate.SetResult(false);
        await pending;

        Assert.That(_remote.Calls, Is.EqualTo(1), "a second confirmation while pending sends nothing");
        Assert.That(_remote.LastRequest.merchant, Is.EqualTo("blacksmith"));
        Assert.That(_session.Message, Is.EqualTo("Oro insuficiente para esta mejora"));
        Assert.That(_store.RemoteRevision, Is.EqualTo(7));
        Assert.That(_store.GetCurrency(), Is.EqualTo(100));
        Assert.That(_store.GetLoadout().Single().Instance, Is.EqualTo(new EquipmentInstance(WandInstanceId)));
    }

    [Test]
    public void Session_CancelAfterSelect_SendsNothingAndChangesNothing()
    {
        BuildSession(TownMerchantType.Blacksmith, 5, 100, ("shield", 3, ShieldWith(0)));
        int commits = 0;
        _store.ProfileCommitted += _ => commits++;
        Assert.That(_session.Select(Target("shield"), NpcUpgradeOperation.UnlockSocket), Is.True);

        _session.Cancel();

        Assert.That(_session.IsConfirming, Is.False);
        Assert.That(_session.IsPending, Is.False);
        Assert.That(_session.Request.transactionId, Is.Null);
        Assert.That(_session.SelectedPreview, Is.Null);
        Assert.That(commits, Is.Zero);
        Assert.That(_store.GetLoadout().Single().Instance, Is.EqualTo(ShieldWith(0)));
        AssertStoreUntouched(100, 1);
    }

    [Test]
    public async Task Session_ConfirmSendsTheUnlockOnce_AndAnAltarRejectionLeavesTheProfileUntouched()
    {
        BuildSession(TownMerchantType.Blacksmith, 5, 300, ("shield", 3, ShieldWith(1)));
        Assert.That(_session.Select(Target("shield"), NpcUpgradeOperation.UnlockSocket), Is.True, _session.Message);
        Assert.That(_session.SelectedPreview.GoldRequired, Is.EqualTo(250));
        _remote.Error = new BackendError { error = "UPGRADE_SOCKET_LIMIT" };

        var pending = _session.ConfirmAsync();
        await _session.ConfirmAsync();
        _remote.Gate.SetResult(false);
        await pending;

        Assert.That(_remote.Calls, Is.EqualTo(1));
        Assert.That(_remote.LastRequest.operation, Is.EqualTo("unlock_socket"));
        Assert.That(_session.Message, Is.EqualTo(AltarMessage));
        Assert.That(_store.RemoteRevision, Is.EqualTo(7));
        Assert.That(_store.GetCurrency(), Is.EqualTo(300));
        Assert.That(_store.GetLoadout().Single().Instance, Is.EqualTo(ShieldWith(1)));
    }

    [Test]
    public void Session_NonWeaponBelowSchemaFive_PreviewIsBlockedAndSelectDoesNotAskForConfirmation()
    {
        GemSocketSet.TryCreate(GemSocketPieceKind.Gloves, 0, out var none, out _);
        BuildSession(TownMerchantType.Blacksmith, 4, 500, ("heavy_armor_gauntlets", 3, new EquipmentInstance(GlovesInstanceId, null, 0, none)));
        var gloves = Target("heavy_armor_gauntlets");

        Assert.That(_session.Preview(gloves, NpcUpgradeOperation.UnlockSocket).BlockReason,
            Is.EqualTo(NpcUpgradeBlockReason.InventoryMigrationRequired));
        Assert.That(_session.Select(gloves, NpcUpgradeOperation.UnlockSocket), Is.False);

        Assert.That(_session.Message, Is.EqualTo(MigrationMessage));
        Assert.That(_session.IsConfirming, Is.False);
        Assert.That(_session.Request.transactionId, Is.Null);
        AssertStoreUntouched(500, 1);
    }

    [Test]
    public void Session_WeaponAtSchemaFour_StillUnlocksItsSocket()
    {
        BuildSession(TownMerchantType.Blacksmith, 4, 100, ("rapier", 4, new EquipmentInstance(RapierInstanceId)));

        Assert.That(_session.Select(Target("rapier"), NpcUpgradeOperation.UnlockSocket), Is.True, _session.Message);
        Assert.That(_session.Request.operation, Is.EqualTo("unlock_socket"));
    }

    private sealed class FakeReconcile : IProfileReconciliation
    {
        public Task<bool> ReconcileAsync() => Task.FromResult(true);
    }

    private sealed class FakeRemote : IRemoteInventoryService, IRemoteUpgradeService
    {
        public int Calls;
        public UpgradeItemRequest LastRequest;
        public BackendError Error;
        public readonly TaskCompletionSource<bool> Gate = new();

        public async Task<(bool success, UpgradeItemResult data, BackendError error)> UpgradeItemAsync(UpgradeItemRequest request)
        {
            Calls++;
            LastRequest = request;
            return (await Gate.Task, default, Error);
        }

        public Task<(bool success, BackendError error)> OrderAsync(InventoryList list, IReadOnlyList<LootId> ids) => throw new NotSupportedException();
        public Task<(bool success, BackendError error)> MoveToLoadoutAsync(LootId id, int amount) => throw new NotSupportedException();
        public Task<(bool success, BackendError error)> MoveToStashAsync(LootId id, int amount) => throw new NotSupportedException();
        public Task<(bool success, BackendError error)> UpdatePreparedEquipmentAsync(PreparedEquipmentLoadout equipment) => throw new NotSupportedException();
    }
}
#endif
