#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using Grimhold.Backend;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// US-95 / TASK-368 T4 (S3, S4; K9, K10, K11): the necklace in the persisted and transported formats. The backend JSON name is
    /// <c>necklace</c> and always present on write; a document or save without it reads as an empty necklace; the local save is
    /// schema 20 and a real schema 19 file still loads; the canonical result string and the protocol follow the backend; and a
    /// socketed necklace survives save, load, admission, unit record and extraction payload unchanged.
    /// </summary>
    public sealed class NecklacePersistenceTests
    {
        private const string CatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";
        private const string Fortitude = "GEM_FORTITUDE_FRAGMENT";
        private static readonly ProfileId Profile = new("19191919191919191919191919191919");
        private static readonly LootId Vitality = new("vitality_necklace");
        private static readonly LootId Protection = new("protection_necklace");

        // A real schema 19 save, written by the build before this change (key order and nulls included). Single quotes stand for
        // double quotes. It has no necklace anywhere: the key is absent from preparedEquipment.
        private const string SchemaNineteenSave =
            "{ 'schemaVersion': 19, 'inventorySchemaVersion': 1, 'requiresEquipmentHydration': false, 'preparedEquipment': { 'weaponSlot1': { 'lootId': 'rapier', 'instance': null }, 'weaponSlot2': null, 'helmet': null, 'armor': null, 'gloves': null, 'boots': { 'lootId': 'placeholder_boots', 'instance': null }, 'offHand1': null, 'offHand2': null }, 'profileId': '19191919191919191919191919191919', 'currency': 777, 'guildReputation': 0, 'level': 1, 'currentExperience': 0, 'lastAppliedProgressionResultSequence': 0, 'lastProgressionReceipt': null, 'appliedProgressionReceipts': [], 'stash': [ { 'slot': 0, 'lootId': 'RES_WITHERED_BONE', 'amount': 5, 'instance': null, 'expeditionId': '', 'origin': '' } ], 'loadout': [ { 'slot': 0, 'lootId': 'placeholder_helmet', 'amount': 1, 'instance': null, 'expeditionId': '', 'origin': '' }, { 'slot': 1, 'lootId': 'arming_sword', 'amount': 1, 'instance': null, 'expeditionId': '', 'origin': '' } ], 'preparedWeaponSlot1': null, 'preparedWeaponSlot2': null, 'preparedWeaponSetAMainHand': 'rapier', 'preparedWeaponSetAOffHand': null, 'preparedWeaponSetBMainHand': null, 'preparedWeaponSetBOffHand': null, 'preparedHelmet': null, 'preparedArmor': null, 'preparedGloves': null, 'preparedBoots': 'placeholder_boots', 'pendingReservation': null, 'admissionPendingReservationId': null, 'pendingExtractionCommit': null, 'pendingDefeatCommit': null, 'appliedExtractionReceipts': [], 'shopIdempotencyWatermark': 0, 'appliedShopTransactionReceipts': [], 'activeMissions': [], 'narrativeChains': [], 'dailyRotation': { 'rotationWindowId': '', 'offeredMissionIds': [], 'recentRotations': [] }, 'weeklyRotation': { 'rotationWindowId': '', 'cycleStartUtcIso': '', 'expiresAtUtcIso': '', 'activeWeeklyMissionIds': [], 'expiredHistory': [] }, 'unlockedAbilityIds': [], 'preparedAbilitySlot1': '', 'preparedAbilitySlot2': '', 'quickSlot1': null, 'quickSlot2': null, 'quickSlot3': null, 'quickSlot4': null, 'vitality': 5, 'resistance': 5, 'strength': 5, 'dexterity': 5, 'intelligence': 5, 'luck': 5, 'availableAttributePoints': 10}";

        private LootDefinitionCatalog _catalog;

        [SetUp]
        public void SetUp()
        {
            _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(CatalogPath);
            Assert.That(_catalog, Is.Not.Null);
        }

        private static string Id(int n) => n.ToString("x").PadLeft(24, 'a');
        private static string Quote(string singleQuoted) => singleQuoted.Replace('\'', '"');

        // ---- K9: DTO and JSON converter -----------------------------------------------------------------------------------

        [Test]
        public void JsonName_OfTheNecklaceSlot_IsNecklace()
        {
            Assert.That(PreparedEquipmentJsonConverter.Name(EquipmentSlot.Necklace), Is.EqualTo("necklace"));
        }

        [Test]
        public void Write_AlwaysIncludesTheNecklaceKey_InBothTheInstanceAndTheLegacyStringFormat()
        {
            JObject instanceFormat = JObject.Parse(JsonConvert.SerializeObject(PreparedEquipmentData.FromLoadout(default)));
            Assert.That(instanceFormat.ContainsKey("necklace"), Is.True);
            Assert.That(instanceFormat["necklace"].Type, Is.EqualTo(JTokenType.Null), "An empty slot is a null entry in the instance format.");

            JObject stringFormat = JObject.Parse(JsonConvert.SerializeObject(new PreparedEquipmentData { weaponSlot1 = "rapier" }));
            Assert.That(stringFormat.ContainsKey("necklace"), Is.True);
            Assert.That((string)stringFormat["necklace"], Is.EqualTo(string.Empty), "An empty slot is an empty string in the legacy format.");

            var withNecklace = new PreparedEquipmentData { necklace = "vitality_necklace" };
            Assert.That((string)JObject.Parse(JsonConvert.SerializeObject(withNecklace))["necklace"], Is.EqualTo("vitality_necklace"));
        }

        [Test]
        public void Read_WithoutTheNecklaceKey_GivesAnEmptyNecklace_AndKeepsEverySlot()
        {
            var data = JsonConvert.DeserializeObject<PreparedEquipmentData>(Quote(
                "{'weaponSlot1':'rapier','helmet':'placeholder_helmet','boots':'placeholder_boots'}"));

            Assert.That(string.IsNullOrEmpty(data.Get(EquipmentSlot.Necklace)), Is.True);
            Assert.That(data.Get(EquipmentSlot.WeaponSetAMainHand), Is.EqualTo("rapier"));
            Assert.That(data.Get(EquipmentSlot.Helmet), Is.EqualTo("placeholder_helmet"));
            Assert.That(data.TryToLoadout(_catalog, false, out PreparedEquipmentLoadout loadout, out string error), Is.True, error);
            Assert.That(loadout.Necklace.IsValid, Is.False);
            Assert.That(loadout.Boots, Is.EqualTo(new LootId("placeholder_boots")));
        }

        [Test]
        public void Read_WithTheNecklaceKey_FillsTheNecklaceSlot_InBothFormats()
        {
            var legacy = JsonConvert.DeserializeObject<PreparedEquipmentData>(Quote("{'weaponSlot1':'rapier','necklace':'vitality_necklace'}"));
            Assert.That(legacy.Get(EquipmentSlot.Necklace), Is.EqualTo("vitality_necklace"));
            Assert.That(legacy.necklace, Is.EqualTo("vitality_necklace"));

            var instanceFormat = JsonConvert.DeserializeObject<PreparedEquipmentData>(Quote(
                "{'necklace':{'lootId':'protection_necklace','instance':{'instanceId':'" + Id(3) + "'}}}"));
            Assert.That(instanceFormat.Get(EquipmentSlot.Necklace), Is.EqualTo("protection_necklace"));
            Assert.That(instanceFormat.instances[EquipmentSlot.Necklace].instanceId, Is.EqualTo(Id(3)));
        }

        [Test]
        public void Loadout_WithANecklaceInstance_RoundTripsThroughTheDtoAndTheJson()
        {
            var instance = new EquipmentInstance(Id(9), null);
            PreparedEquipmentLoadout loadout = new PreparedEquipmentLoadout(new LootId("rapier"), default, mainAInstance: new EquipmentInstance(Id(8), null))
                .With(EquipmentSlot.Necklace, Vitality, instance);

            string json = JsonConvert.SerializeObject(PreparedEquipmentData.FromLoadout(loadout));
            var back = JsonConvert.DeserializeObject<PreparedEquipmentData>(json);

            Assert.That(back.TryToLoadout(_catalog, requireIdentity: true, out PreparedEquipmentLoadout restored, out string error), Is.True, error);
            Assert.That(restored.Necklace, Is.EqualTo(Vitality));
            Assert.That(restored.GetInstance(EquipmentSlot.Necklace).InstanceId, Is.EqualTo(Id(9)));
            Assert.That(restored.WeaponSetAMainHand, Is.EqualTo(new LootId("rapier")));
        }

        [Test]
        public void TryToLoadout_ANecklaceInAnotherSlot_OrAnArmorPieceInTheNecklaceSlot_IsRejected()
        {
            var necklaceAsHelmet = new PreparedEquipmentData { helmet = "vitality_necklace" };
            var helmetAsNecklace = new PreparedEquipmentData { necklace = "placeholder_helmet" };

            Assert.That(necklaceAsHelmet.TryToLoadout(_catalog, false, out _, out _), Is.False);
            Assert.That(helmetAsNecklace.TryToLoadout(_catalog, false, out _, out _), Is.False);
        }

        [Test]
        public void PutBody_CarriesTheNecklace_InTheInstanceFormatAndInTheStringFormat()
        {
            PreparedEquipmentLoadout loadout = default(PreparedEquipmentLoadout)
                .With(EquipmentSlot.WeaponSetAMainHand, new LootId("rapier"), new EquipmentInstance(Id(1), null))
                .With(EquipmentSlot.Necklace, Vitality, new EquipmentInstance(Id(2), null));

            JObject instanceBody = JObject.Parse(InventoryRequestJson.Encode(new UpdatePreparedEquipmentRequest
            {
                instanceEquipment = PreparedEquipmentData.FromLoadout(loadout), expectedRevision = 3
            }));
            Assert.That((string)instanceBody["necklace"]["lootId"], Is.EqualTo("vitality_necklace"));
            Assert.That((string)instanceBody["necklace"]["instanceId"], Is.EqualTo(Id(2)));
            Assert.That(instanceBody["helmet"].Type, Is.EqualTo(JTokenType.Null));

            JObject emptyBody = JObject.Parse(InventoryRequestJson.Encode(new UpdatePreparedEquipmentRequest
            {
                instanceEquipment = PreparedEquipmentData.FromLoadout(loadout.Without(EquipmentSlot.Necklace)), expectedRevision = 4
            }));
            Assert.That(emptyBody.ContainsKey("necklace"), Is.True, "An old route turns a missing key into an unequip, so the key is always sent.");
            Assert.That(emptyBody["necklace"].Type, Is.EqualTo(JTokenType.Null));

            JObject stringBody = JObject.Parse(InventoryRequestJson.Encode(new UpdatePreparedEquipmentRequest
            {
                weaponSlot1 = "rapier", necklace = "protection_necklace", expectedRevision = 5
            }));
            Assert.That((string)stringBody["necklace"], Is.EqualTo("protection_necklace"));
        }

        [Test]
        public void IdOnlyBodies_CarryEveryEquipmentSlot_NecklaceIncluded_NoHandBuiltListCanDropOne()
        {
            PreparedEquipmentLoadout everything = default(PreparedEquipmentLoadout)
                .With(EquipmentSlot.WeaponSetAMainHand, new LootId("rapier")).With(EquipmentSlot.WeaponSetBMainHand, new LootId("arming_sword"))
                .With(EquipmentSlot.Helmet, new LootId("placeholder_helmet")).With(EquipmentSlot.Armor, new LootId("placeholder_armor"))
                .With(EquipmentSlot.Gloves, new LootId("heavy_armor_gauntlets")).With(EquipmentSlot.Boots, new LootId("placeholder_boots"))
                .With(EquipmentSlot.WeaponSetAOffHand, new LootId("shield")).With(EquipmentSlot.WeaponSetBOffHand, new LootId("shield"))
                .With(EquipmentSlot.Necklace, Protection);

            foreach (string empty in new string[] { null, "" })
            {
                PreparedEquipmentData ids = PreparedEquipmentData.FromLoadoutIds(everything, empty);
                Assert.That(ids.necklace, Is.EqualTo("protection_necklace"), "The extraction commit bodies must carry the necklace.");
                foreach (EquipmentSlot slot in EquipmentSlotRules.AllSlots)
                    Assert.That(ids.Get(slot), Is.EqualTo(everything.Get(slot).Value), slot.ToString());
                Assert.That(PreparedEquipmentData.FromLoadoutIds(default, empty).necklace, Is.EqualTo(empty));
            }

            // The PUT body (string format): every slot name is a field of the request and carries its id.
            UpdatePreparedEquipmentRequest request = UpdatePreparedEquipmentRequest.From(PreparedEquipmentData.FromLoadoutIds(everything, ""), 9);
            Assert.That(request.expectedRevision, Is.EqualTo(9));
            Assert.That(request.necklace, Is.EqualTo("protection_necklace"), "A missing key would unequip the necklace on the backend.");
            foreach (EquipmentSlot slot in EquipmentSlotRules.AllSlots)
            {
                System.Reflection.FieldInfo field = typeof(UpdatePreparedEquipmentRequest).GetField(PreparedEquipmentJsonConverter.Name(slot));
                Assert.That(field, Is.Not.Null, $"The PUT request has no field for {slot}.");
                Assert.That((string)field.GetValue(request), Is.EqualTo(everything.Get(slot).Value), slot.ToString());
            }
        }

        [Test]
        public void LootEntry_ANecklaceNeverBindsAChestShapedOrLeveledBlock_NorMoreThanItsOwnSocket()
        {
            LootDefinition definition = DefinitionOf(Vitality);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, 1, out GemSocketSet chestShaped, out string error), Is.True, error);
            var armorShaped = new LootEntry(Vitality, 1, gemSockets: chestShaped, isEquipmentUnit: true);
            Assert.That(armorShaped.TryToUnitRecord(definition, _catalog, out _, out _), Is.False,
                "The armor shape (upgradeLevel with sockets) is not the necklace shape.");

            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Necklace, 1, out GemSocketSet own, out error), Is.True, error);
            Assert.That(new LootEntry(Vitality, 1, gemSockets: own, isEquipmentUnit: true).TryToUnitRecord(definition, _catalog, out _, out error), Is.True, error);

            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, 2, default, default, out WeaponInstanceModifiers twoSockets, out error),
                Is.True, error);
            Assert.That(new LootEntry(Vitality, 1, twoSockets, isEquipmentUnit: true).TryToUnitRecord(definition, _catalog, out _, out _), Is.False,
                "A weapon-shaped block holds the necklace socket only up to the necklace maximum.");
        }

        // ---- K9: the local save --------------------------------------------------------------------------------------------

        [Test]
        public void LocalSave_IsSchemaTwentyOne()
        {
            Assert.That(LocalProfileSnapshot.CurrentSchemaVersion, Is.EqualTo(21), "US-102: the save that carries per-unit traceability.");
        }

        [Test]
        public void LocalSave_ARealSchema19File_LoadsWithoutErrors_WithAnEmptyNecklaceAndEverythingElseIntact()
        {
            bool decoded = LocalProfileSaveCodec.TryDecode(Quote(SchemaNineteenSave), Profile, _catalog,
                out LocalProfileSnapshot snapshot, out LocalProfilePersistenceStatus status, out string error);

            Assert.That(decoded, Is.True, error);
            Assert.That(status, Is.EqualTo(LocalProfilePersistenceStatus.Ready));
            Assert.That(snapshot.PreparedEquipment.Necklace.IsValid, Is.False, "A profile saved before this change has no necklace.");
            Assert.That(snapshot.PreparedEquipment.WeaponSetAMainHand, Is.EqualTo(new LootId("rapier")));
            Assert.That(snapshot.PreparedEquipment.Boots, Is.EqualTo(new LootId("placeholder_boots")));
            Assert.That(snapshot.Currency, Is.EqualTo(777));
            Assert.That(snapshot.Stash, Is.EqualTo(new[] { new StashItem(new LootId("RES_WITHERED_BONE"), 5, 0) }));
            Assert.That(snapshot.Loadout, Is.EqualTo(new[]
            {
                new StashItem(new LootId("placeholder_helmet"), 1, 0), new StashItem(new LootId("arming_sword"), 1, 1)
            }));
            Assert.That(snapshot.SchemaVersion, Is.EqualTo(LocalProfileSnapshot.CurrentSchemaVersion));
        }

        [Test]
        public void LocalSave_ASchema19File_IsSavedBackAsSchema20_AndStillLoads()
        {
            Assert.That(LocalProfileSaveCodec.TryDecode(Quote(SchemaNineteenSave), Profile, _catalog, out LocalProfileSnapshot snapshot, out _, out string error),
                Is.True, error);

            string rewritten = LocalProfileSaveCodec.Encode(snapshot);

            JObject document = JObject.Parse(rewritten);
            Assert.That((int)document["schemaVersion"], Is.EqualTo(21));
            Assert.That(((JObject)document["preparedEquipment"]).ContainsKey("necklace"), Is.True);
            Assert.That(LocalProfileSaveCodec.TryDecode(rewritten, Profile, _catalog, out LocalProfileSnapshot again, out _, out error), Is.True, error);
            Assert.That(again.PreparedEquipment.Necklace.IsValid, Is.False);
            Assert.That(again.PreparedEquipment.WeaponSetAMainHand, Is.EqualTo(new LootId("rapier")));
        }

        [Test]
        public void LocalSave_AnEquippedNecklaceWithAnInstance_RoundTrips()
        {
            var snapshot = new LocalProfileSnapshot { ProfileId = Profile };
            snapshot.PreparedEquipment = new PreparedEquipmentLoadout(
                new LootId("rapier"), default, necklace: Vitality, necklaceInstance: new EquipmentInstance(Id(4), null),
                mainAInstance: new EquipmentInstance(Id(8), null));

            string json = LocalProfileSaveCodec.Encode(snapshot);

            Assert.That((string)JObject.Parse(json)["preparedEquipment"]["necklace"]["lootId"], Is.EqualTo("vitality_necklace"));
            Assert.That(LocalProfileSaveCodec.TryDecode(json, Profile, _catalog, out LocalProfileSnapshot loaded, out _, out string error), Is.True, error);
            Assert.That(loaded.PreparedEquipment.Necklace, Is.EqualTo(Vitality));
            Assert.That(loaded.PreparedEquipment.GetInstance(EquipmentSlot.Necklace).InstanceId, Is.EqualTo(Id(4)));
            Assert.That(LocalProfileSaveCodec.Encode(loaded), Is.EqualTo(json), "Saving what was loaded changes nothing.");
        }

        [Test]
        public void LocalSave_APendingReservationKeepsTheNecklaceToo()
        {
            var prepared = new PreparedEquipmentLoadout(
                new LootId("rapier"), default, necklace: Protection, necklaceInstance: new EquipmentInstance(Id(5), null),
                mainAInstance: new EquipmentInstance(Id(6), null));
            var snapshot = new LocalProfileSnapshot { ProfileId = Profile };
            snapshot.PendingReservation = new PendingLoadoutReservation("reservation-necklace", new List<StashItem>(), prepared);

            Assert.That(LocalProfileSaveCodec.TryDecode(LocalProfileSaveCodec.Encode(snapshot), Profile, _catalog,
                out LocalProfileSnapshot loaded, out _, out string error), Is.True, error);

            Assert.That(loaded.PendingReservation.PreparedEquipment.Necklace, Is.EqualTo(Protection));
        }

        [Test]
        public void LocalSave_AVersionAboveCurrentIsStillRefused_AsUnsupported()
        {
            JObject document = JObject.Parse(Quote(SchemaNineteenSave));
            document["schemaVersion"] = LocalProfileSnapshot.CurrentSchemaVersion + 1;

            bool decoded = LocalProfileSaveCodec.TryDecode(document.ToString(), Profile, _catalog, out _, out LocalProfilePersistenceStatus status, out string error);

            Assert.That(decoded, Is.False);
            Assert.That(status, Is.EqualTo(LocalProfilePersistenceStatus.UnsupportedVersion));
            Assert.That(error, Does.Contain((LocalProfileSnapshot.CurrentSchemaVersion + 1).ToString()));

            document["schemaVersion"] = LocalProfileSnapshot.CurrentSchemaVersion;
            Assert.That(LocalProfileSaveCodec.TryDecode(document.ToString(), Profile, _catalog, out _, out _, out error), Is.True, error);
        }

        // ---- K10: protocol and canonical string ---------------------------------------------------------------------------

        [Test]
        public void Protocol_IsNine()
        {
            Assert.That(InventoryProtocol.Version, Is.EqualTo("9"));
        }

        [Test]
        public void Canonical_TheFullExampleMatchesTheBackendStringCharacterForCharacter()
        {
            var items = new[] { new InventoryItemData { lootId = "res_withered_bone", amount = 2 } };
            var equipment = new PreparedEquipmentData { weaponSlot1 = "arming_sword", necklace = "vitality_necklace" };

            string canonical = RaidResultCanonicalizer.BuildCanonicalResultString(
                "raid-1", "res-1", "acc-1", items, equipment, 40, "2026-12-11T12:00:00.000Z");

            Assert.That(canonical, Is.EqualTo(
                "raid-1|res-1|acc-1|res_withered_bone:2|armor=;boots=;gloves=;helmet=;offHand1=;offHand2=;weaponSlot1=arming_sword;weaponSlot2=;necklace=vitality_necklace|40|2026-12-11T12:00:00.000Z"));
        }

        [Test]
        public void Canonical_TheNecklaceIsAlwaysPresentAndLast_TrimmedAndLowercased()
        {
            string empty = RaidResultCanonicalizer.BuildCanonicalResultString("r", "x", "t", null, new PreparedEquipmentData(), 0, "i");
            Assert.That(empty, Is.EqualTo("r|x|t||armor=;boots=;gloves=;helmet=;offHand1=;offHand2=;weaponSlot1=;weaponSlot2=;necklace=|0|i"));

            string padded = RaidResultCanonicalizer.BuildCanonicalResultString(
                "r", "x", "t", null, new PreparedEquipmentData { necklace = "  Mystic_Necklace " }, 0, "i");
            Assert.That(padded, Does.Contain(";weaponSlot2=;necklace=mystic_necklace|"));
        }

        // ---- K9 / K11: a socketed necklace end to end ---------------------------------------------------------------------

        private string SocketedDocument(string sockets, string instance = null) =>
            Quote("{'inventorySchemaVersion':7,'revision':3,'loadout':[],'stash':[],'preparedEquipment':{" +
                  "'weaponSlot1':{'lootId':'arming_sword','instance':{'instanceId':'" + Id(5) + "'}}," +
                  "'necklace':{'lootId':'vitality_necklace','instance':{'instanceId':'" + Id(6) + "','modifiers':" + sockets + "}}}}");

        private LocalProfileSnapshot Hydrate(string json, out bool ok)
        {
            var snapshot = new LocalProfileSnapshot { ProfileId = Profile, RequiresEquipmentHydration = true };
            ok = ApplicationStashServiceBootstrapper.HydrateSnapshot(
                Profile, snapshot, JsonConvert.DeserializeObject<InventoryData>(json), null, _catalog, null);
            return snapshot;
        }

        private static string OneGemSocket() =>
            "{'gemSocketCount':1,'gems':[{'instanceId':'" + Id(7) + "','lootId':'" + Fortitude + "','origin':'town'}]}";

        [Test]
        public void Hydration_AnEquippedNecklaceWithOneSocketAndAGem_IsBoundToItsOwnKind()
        {
            LocalProfileSnapshot snapshot = Hydrate(SocketedDocument(OneGemSocket()), out bool ok);

            Assert.That(ok, Is.True);
            EquipmentInstance necklace = snapshot.PreparedEquipment.GetInstance(EquipmentSlot.Necklace);
            Assert.That(snapshot.PreparedEquipment.Necklace, Is.EqualTo(Vitality));
            Assert.That(necklace.GemSocketCount, Is.EqualTo(1));
            Assert.That(necklace.GemSockets.Kind, Is.EqualTo(GemSocketPieceKind.Necklace), "Not decoded as a Chest-shaped set.");
            Assert.That(necklace.ArmorUpgradeLevel, Is.Zero);
        }

        [TestCase("{'gemSocketCount':2,'gems':[null,null]}")]
        [TestCase("{'upgradeLevel':1}")]
        [TestCase("{'upgradeLevel':0,'gemSocketCount':1,'gems':[null]}")]
        [TestCase("{'gemSocketCount':0,'gems':[]}")]
        public void Hydration_ANecklaceBlockOutsideItsContract_IsRejected(string modifiers)
        {
            Hydrate(SocketedDocument(modifiers), out bool ok);

            Assert.That(ok, Is.False, "A necklace holds at most one socket, no armor level and never an empty socket block.");
        }

        [Test]
        public void Chain_SaveLoadAdmissionRecordAndExtractionPayload_KeepTheSocketedNecklaceUnchanged()
        {
            // Backend document -> local cache.
            LocalProfileSnapshot hydrated = Hydrate(SocketedDocument(OneGemSocket()), out bool ok);
            Assert.That(ok, Is.True);
            EquipmentInstance original = hydrated.PreparedEquipment.GetInstance(EquipmentSlot.Necklace);

            // Local save -> load.
            Assert.That(LocalProfileSaveCodec.TryDecode(LocalProfileSaveCodec.Encode(hydrated), Profile, _catalog,
                out LocalProfileSnapshot loaded, out _, out string error), Is.True, error);
            EquipmentInstance afterSave = loaded.PreparedEquipment.GetInstance(EquipmentSlot.Necklace);
            Assert.That(afterSave, Is.EqualTo(original));

            // Admission data from the reservation, then through the admission token.
            Assert.That(RaidCode.TryParse("123456", out RaidCode code), Is.True);
            var reservation = new PendingLoadoutReservation(System.Guid.NewGuid().ToString("N"), new List<StashItem>(), loaded.PreparedEquipment);
            Assert.That(RaidAdmissionData.TryCreate(code, Profile, reservation, ProgressionBalanceDefaults.InitialCharacterAttributeState,
                1, 0, 0, out RaidAdmissionData admission), Is.True);
            Assert.That(RaidAdmissionDataCodec.TryEncode(admission, out byte[] token), Is.True);
            Assert.That(RaidAdmissionDataCodec.TryDecode(token, _catalog, out RaidAdmissionData decoded), Is.True);

            EquipmentUnitNetworkData record = RecordOf(admission);
            Assert.That(record.IsEmpty, Is.False);
            Assert.That(RecordOf(decoded), Is.EqualTo(record), "The admission token carries the same record.");
            Assert.That(record.TryResolve(GemSocketPieceKind.Necklace, _catalog, out GemSocketSet sockets, out int level, out _), Is.True);
            Assert.That(sockets.Count, Is.EqualTo(1));
            Assert.That(sockets.TryGetSocket(0, out WeaponGemSocket socket) && socket.IsOccupied && socket.GemLootId.Value == Fortitude, Is.True);
            Assert.That(level, Is.Zero);

            // Extraction: slot indices and words -> prepared equipment -> the result body.
            int necklaceSlot = System.Array.IndexOf(ExtractionPayloadBuilder.SlotOrder, EquipmentSlot.Necklace);
            Assert.That(necklaceSlot, Is.GreaterThanOrEqualTo(0), "The extraction slot order lists the necklace.");
            var slotIndices = new int[ExtractionPayloadBuilder.SlotCount];
            for (int index = 0; index < slotIndices.Length; index++) slotIndices[index] = -1;
            var slotWords = new int[ExtractionPayloadBuilder.SlotWordCount];
            Assert.That(_catalog.TryGetIndex(Vitality, out slotIndices[necklaceSlot]), Is.True);
            slotWords[necklaceSlot * 2] = record.Word0;
            slotWords[necklaceSlot * 2 + 1] = record.Word1;
            Assert.That(ExtractionPayloadBuilder.TryBuildPrepared(_catalog, slotIndices, slotWords, out PreparedEquipmentLoadout prepared), Is.True);
            Assert.That(prepared.Necklace, Is.EqualTo(Vitality));
            // The Raid is id-free: the socket keeps its gem template, while the backend issues the gem instance on extraction.
            GemSocketSet extracted = prepared.GetInstance(EquipmentSlot.Necklace).GemSockets;
            Assert.That(extracted.Count, Is.EqualTo(original.GemSockets.Count));
            Assert.That(extracted.TryGetSocket(0, out WeaponGemSocket extractedGem) && extractedGem.GemLootId.Value == Fortitude, Is.True);

            JObject body = JObject.Parse(InventoryRequestJson.Encode(ResultRequest(prepared)));
            JToken necklace = body["preparedEquipment"]["necklace"];
            Assert.That(JToken.DeepEquals(necklace, JObject.Parse(Quote(
                "{'lootId':'vitality_necklace','modifiers':{'gemSocketCount':1,'gems':['" + Fortitude + "']}}"))), Is.True, necklace.ToString());
        }

        [Test]
        public void ExtractionPayload_ANecklaceWithoutASocket_OmitsModifiers_AndNeverCarriesImbueOrLevel()
        {
            PreparedEquipmentLoadout prepared = default(PreparedEquipmentLoadout)
                .With(EquipmentSlot.Necklace, Protection, EquipmentInstance.PlainCache(DefinitionOf(Protection)));

            JObject body = JObject.Parse(InventoryRequestJson.Encode(ResultRequest(prepared)));
            var necklace = (JObject)body["preparedEquipment"]["necklace"];

            Assert.That((string)necklace["lootId"], Is.EqualTo("protection_necklace"));
            Assert.That(necklace.ContainsKey("modifiers"), Is.False, "{gemSocketCount:0, gems:[]} would invalidate the whole result.");
            Assert.That(necklace.ContainsKey("imbue"), Is.False);
            Assert.That(necklace.ContainsKey("upgradeLevel"), Is.False);
            Assert.That(((JObject)body["preparedEquipment"]).ContainsKey("helmet"), Is.True);
            Assert.That(body["preparedEquipment"]["helmet"].Type, Is.EqualTo(JTokenType.Null));
        }

        [Test]
        public void ExtractionPayload_ASocketedNecklaceWithAnEmptySocket_WritesOnlyTheSocketFields()
        {
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Necklace, 1, out GemSocketSet empty, out string error), Is.True, error);
            PreparedEquipmentLoadout prepared = default(PreparedEquipmentLoadout)
                .With(EquipmentSlot.Necklace, Vitality, new EquipmentInstance(null, null, 0, empty));

            JObject body = JObject.Parse(InventoryRequestJson.Encode(ResultRequest(prepared)));

            Assert.That(JToken.DeepEquals(body["preparedEquipment"]["necklace"]["modifiers"],
                JObject.Parse(Quote("{'gemSocketCount':1,'gems':[null]}"))), Is.True, body["preparedEquipment"]["necklace"].ToString());
        }

        [Test]
        public void Mapper_ANecklaceWithOneSocketIsProjected_AndTwoSocketsOrALevelAreRefusedWithoutACatalog()
        {
            const string attributes = "\"characterAttributes\":{\"vitality\":5,\"resistance\":5,\"strength\":5,\"dexterity\":5,\"intelligence\":5,\"luck\":5,\"availablePoints\":0},\"preparedAbilities\":{}";
            string Body(string modifiers) => "{\"level\":1,\"experience\":0," + attributes +
                ",\"items\":[],\"preparedEquipment\":{\"weaponSlot1\":\"arming_sword\",\"necklace\":{\"lootId\":\"vitality_necklace\",\"modifiers\":" +
                Quote(modifiers) + "}}}";

            var one = JsonConvert.DeserializeObject<AuthoritativeRaidAdmissionSnapshotDto>(Body("{'gemSocketCount':1,'gems':['" + Fortitude + "']}"));
            Assert.That(RaidAdmissionSnapshotMapper.TryProject(one, out _, out _, out _, out PreparedEquipmentLoadout projected), Is.True);
            Assert.That(projected.Necklace, Is.EqualTo(Vitality));
            Assert.That(projected.GetInstance(EquipmentSlot.Necklace).GemSockets.Kind, Is.EqualTo(GemSocketPieceKind.Necklace));
            Assert.That(projected.GetInstance(EquipmentSlot.Necklace).GemSocketCount, Is.EqualTo(1));

            var two = JsonConvert.DeserializeObject<AuthoritativeRaidAdmissionSnapshotDto>(Body("{'gemSocketCount':2,'gems':[null,null]}"));
            Assert.That(RaidAdmissionSnapshotMapper.TryProject(two, out _, out _, out _, out _), Is.False, "Bounded by its own piece kind (max 1).");

            var leveled = JsonConvert.DeserializeObject<AuthoritativeRaidAdmissionSnapshotDto>(Body("{'upgradeLevel':1}"));
            Assert.That(RaidAdmissionSnapshotMapper.TryProject(leveled, out _, out _, out _, out _), Is.False, "A necklace has no armor level.");
        }

        // ---- helpers -------------------------------------------------------------------------------------------------------

        private EquipmentUnitNetworkData RecordOf(in RaidAdmissionData admission)
        {
            int entry = admission.GetEntryIndexPlusOne(EquipmentSlot.Necklace);
            Assert.That(entry, Is.GreaterThan(0), "The admission data references the necklace.");
            LootEntry loot = admission.ReservedLoadout[entry - 1];
            Assert.That(loot.LootId, Is.EqualTo(Vitality));
            Assert.That(loot.TryToUnitRecord(DefinitionOf(Vitality), _catalog, out EquipmentUnitNetworkData record, out string error), Is.True, error);
            return record;
        }

        private LootDefinition DefinitionOf(LootId id)
        {
            Assert.That(_catalog.TryGet(id.Value, out LootDefinition definition), Is.True, id.Value);
            return definition;
        }

        private static PublishExtractionResultRequest ResultRequest(PreparedEquipmentLoadout prepared) => new()
        {
            raidId = "raid", resultId = "raid:profile:1", resultSequence = 1, targetCharacterId = "profile",
            items = new InventoryItemData[0], preparedEquipment = PreparedEquipmentData.FromLoadout(prepared),
            experienceGranted = 0, issuedAt = "now", hostSignature = ""
        };
    }
}
#endif
