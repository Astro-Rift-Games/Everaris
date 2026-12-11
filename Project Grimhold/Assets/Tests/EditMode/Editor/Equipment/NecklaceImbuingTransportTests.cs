#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Text;
using Grimhold.Backend;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// US-95 / TASK-369 T7 (S14, M7 of the unit): the imbuing of a necklace in every persisted and transported format. A socketless imbued
    /// necklace is exactly <c>{ imbue }</c> and never gains an <c>upgradeLevel</c> (D-a); with its socket it is <c>{ gemSocketCount, gems,
    /// imbue }</c>; <c>imbue</c> exists only from inventory schema 6. The chain covers the backend document, the local save and
    /// reload (schema 20), the Raid admission ticket and token, the unit record and the extraction payload. The Raid state, the corpse
    /// and the Host Migration state copy are in the PlayMode fixtures; the shared wire table is in <see cref="Tests.EditMode.Stash"/>.
    /// </summary>
    public sealed class NecklaceImbuingTransportTests
    {
        private const string CatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";
        private const string Fortitude = "GEM_FORTITUDE_FRAGMENT";
        private const string Attributes = "\"characterAttributes\":{\"vitality\":5,\"resistance\":5,\"strength\":5,\"dexterity\":5,\"intelligence\":5,\"luck\":5,\"availablePoints\":0},\"preparedAbilities\":{}";
        private const string ReservationId = "0123456789abcdef0123456789abcdef";
        private static readonly ProfileId Profile = new("19191919191919191919191919191919");
        private static readonly LootId Vitality = new("vitality_necklace");

        private static readonly ImbueElement[] Elements =
            { ImbueElement.Fire, ImbueElement.Ice, ImbueElement.Lightning, ImbueElement.Toxic };

        private LootDefinitionCatalog _catalog;

        [OneTimeSetUp]
        public void LoadCatalog() => _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(CatalogPath);

        private static string Id(int n) => n.ToString("x").PadLeft(24, 'a');
        private static string Quote(string singleQuoted) => singleQuoted.Replace('\'', '"');
        private static string Token(ImbueElement element) => GemImbuingRules.GetElementToken(element);
        private static string ImbueJson(ImbueElement element) => "{'element':'" + Token(element) + "'}";

        private static GemSocketSet Sockets(int count)
        {
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Necklace, count, out GemSocketSet set, out string error), Is.True, error);
            return set;
        }

        private LootDefinition Def(string id)
        {
            Assert.That(_catalog.TryGet(id, out LootDefinition definition), Is.True, id);
            return definition;
        }

        // ---- the wire, written: the exact shapes ------------------------------------------------------------------------------

        [Test]
        public void ASocketlessImbuedNecklace_WritesExactlyImbueAlone_NeverAnUpgradeLevelNorSocketFields()
        {
            foreach (ImbueElement element in Elements)
            {
                var necklace = new EquipmentInstance(Id(1), null, 0, default, new EquipmentImbue(element), GemSocketPieceKind.Necklace);

                JToken modifiers = JObject.Parse(JsonConvert.SerializeObject(EquipmentInstanceData.FromInstance(necklace)))["modifiers"];

                Assert.That(JToken.DeepEquals(modifiers, JObject.Parse(Quote("{'imbue':" + ImbueJson(element) + "}"))), Is.True, $"{element}: {modifiers}");
                Assert.That(((JObject)modifiers).ContainsKey("upgradeLevel"), Is.False, "The necklace has no upgrade level.");
            }
        }

        [Test]
        public void AnImbuedNecklaceWithItsSocket_WritesTheSocketFieldsThenTheImbuing()
        {
            var necklace = new EquipmentInstance(Id(1), null, 0, Sockets(1), new EquipmentImbue(ImbueElement.Toxic));

            JToken modifiers = JObject.Parse(JsonConvert.SerializeObject(EquipmentInstanceData.FromInstance(necklace)))["modifiers"];

            Assert.That(modifiers.ToString(Formatting.None), Is.EqualTo(Quote("{'gemSocketCount':1,'gems':[null],'imbue':{'element':'TOXIC'}}")));
        }

        [Test]
        public void ANecklaceWithoutAnImbuing_SerializesExactlyAsBefore()
        {
            string plain = JsonConvert.SerializeObject(EquipmentInstanceData.FromInstance(new EquipmentInstance(Id(1))));
            string socket = JObject.Parse(JsonConvert.SerializeObject(EquipmentInstanceData.FromInstance(
                new EquipmentInstance(Id(1), null, 0, Sockets(1)))))["modifiers"].ToString(Formatting.None);

            Assert.That(JObject.Parse(plain)["modifiers"].Type, Is.EqualTo(JTokenType.Null), "A plain necklace has no modifiers.");
            Assert.That(socket, Is.EqualTo(Quote("{'gemSocketCount':1,'gems':[null]}")));
            Assert.That(plain, Does.Not.Contain("imbue"));
        }

        // ---- the wire, read -------------------------------------------------------------------------------------------------------

        private bool Parse(string modifiers, bool imbue, out EquipmentInstance instance, out string error, bool pieceSockets = true)
        {
            string json = Quote("{'instanceId':'" + Id(1) + "','modifiers':" + modifiers + "}");
            try
            {
                var data = JsonConvert.DeserializeObject<EquipmentInstanceData>(json);
                return data.TryToInstance(Def("vitality_necklace"), true, out instance, out error, _catalog, requireGemIdentity: true,
                    pieceSockets: pieceSockets, imbue: imbue);
            }
            catch (JsonException exception)
            {
                instance = null;
                error = exception.Message;
                return false;
            }
        }

        [Test]
        public void ASocketlessImbuedNecklace_IsReadAsANecklace_WithItsImbuingAndNoSocketNoLevel()
        {
            foreach (ImbueElement element in Elements)
            {
                Assert.That(Parse("{'imbue':" + ImbueJson(element) + "}", true, out EquipmentInstance instance, out string error), Is.True, $"{element}: {error}");
                Assert.That(instance.Imbue, Is.EqualTo(new EquipmentImbue(element)));
                Assert.That(instance.PieceKind, Is.EqualTo(GemSocketPieceKind.Necklace));
                Assert.That(instance.GemSocketCount, Is.Zero);
                Assert.That(instance.ArmorUpgradeLevel, Is.Zero);
            }
        }

        [Test]
        public void AnImbuedNecklaceWithItsSocket_IsRead_EmptyOrWithAnInstalledGem()
        {
            Assert.That(Parse("{'gemSocketCount':1,'gems':[null],'imbue':" + ImbueJson(ImbueElement.Ice) + "}", true, out EquipmentInstance empty, out string error), Is.True, error);
            Assert.That(empty.GemSocketCount, Is.EqualTo(1));
            Assert.That(empty.GemSockets.Kind, Is.EqualTo(GemSocketPieceKind.Necklace));
            Assert.That(empty.Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Ice)));

            string gem = "{'instanceId':'" + Id(2) + "','lootId':'" + Fortitude + "','origin':'town'}";
            Assert.That(Parse("{'gemSocketCount':1,'gems':[" + gem + "],'imbue':" + ImbueJson(ImbueElement.Fire) + "}", true, out EquipmentInstance full, out error), Is.True, error);
            Assert.That(full.TryGetGemSocket(0, out WeaponGemSocket socket) && socket.IsOccupied && socket.GemLootId.Value == Fortitude, Is.True);
            Assert.That(full.Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Fire)));
        }

        [Test]
        public void EveryValidShape_RoundTripsThroughTheWire_Unchanged()
        {
            foreach (ImbueElement element in Elements)
            {
                foreach (EquipmentInstance original in new[]
                {
                    new EquipmentInstance(Id(1), null, 0, default, new EquipmentImbue(element), GemSocketPieceKind.Necklace),
                    new EquipmentInstance(Id(1), null, 0, Sockets(1), new EquipmentImbue(element))
                })
                {
                    string modifiers = JObject.Parse(JsonConvert.SerializeObject(EquipmentInstanceData.FromInstance(original)))["modifiers"].ToString(Formatting.None);

                    Assert.That(Parse(modifiers, true, out EquipmentInstance read, out string error), Is.True, $"{element} {modifiers}: {error}");
                    Assert.That(read, Is.EqualTo(original), modifiers);
                }
            }
        }

        [TestCase("{'upgradeLevel':0,'imbue':{'element':'FIRE'}}", Description = "an armor level beside the imbuing")]
        [TestCase("{'upgradeLevel':1,'gemSocketCount':1,'gems':[null],'imbue':{'element':'FIRE'}}")]
        [TestCase("{'primary':{'attribute':'strength','grade':'E'},'imbue':{'element':'FIRE'}}", Description = "scaling")]
        [TestCase("{'gemSocketCount':2,'gems':[null,null],'imbue':{'element':'FIRE'}}", Description = "two sockets")]
        [TestCase("{'gemSocketCount':0,'gems':[],'imbue':{'element':'FIRE'}}", Description = "an explicit zero count")]
        [TestCase("{'gemSocketCount':1,'imbue':{'element':'FIRE'}}", Description = "one socket field alone")]
        [TestCase("{'gems':[null],'imbue':{'element':'FIRE'}}")]
        [TestCase("{'imbue':null}", Description = "an explicit null imbuing")]
        [TestCase("{'imbue':{'element':'WIND'}}", Description = "an unknown element")]
        [TestCase("{'imbue':{'element':'fire'}}")]
        [TestCase("{'imbue':{'element':'FIRE','level':1}}", Description = "a level")]
        [TestCase("{}", Description = "an empty block is not 'no modifiers'")]
        public void ANecklaceBlockOutsideItsContract_IsRejected(string modifiers)
        {
            Assert.That(Parse(modifiers, true, out _, out _), Is.False, modifiers);
        }

        [Test]
        public void TheImbuing_NeedsSchemaSix_AndIsRejectedExplicitlyBelow_NeverDropped()
        {
            Assert.That(Parse("{'imbue':" + ImbueJson(ImbueElement.Fire) + "}", false, out _, out string error), Is.False);
            Assert.That(error, Does.Contain("imbuing"), "The explicit rejection names the imbuing.");
            Assert.That(Parse("{'gemSocketCount':1,'gems':[null],'imbue':" + ImbueJson(ImbueElement.Fire) + "}", false, out _, out error), Is.False);
            Assert.That(Parse("{'imbue':" + ImbueJson(ImbueElement.Fire) + "}", true, out _, out _, pieceSockets: false), Is.False,
                "Below schema 5 a necklace carries no modifiers at all.");
        }

        // ---- the whole chain, per element and per shape ---------------------------------------------------------------------------

        private string Document(string modifiers) =>
            Quote("{'inventorySchemaVersion':7,'revision':3,'loadout':[],'stash':[],'preparedEquipment':{" +
                  "'weaponSlot1':{'lootId':'arming_sword','instance':{'instanceId':'" + Id(5) + "'}}," +
                  "'necklace':{'lootId':'vitality_necklace','instance':{'instanceId':'" + Id(6) + "','modifiers':" + modifiers + "}}}}");

        private LocalProfileSnapshot Hydrate(string json, out bool ok)
        {
            var snapshot = new LocalProfileSnapshot { ProfileId = Profile, RequiresEquipmentHydration = true };
            ok = ApplicationStashServiceBootstrapper.HydrateSnapshot(Profile, snapshot, JsonConvert.DeserializeObject<InventoryData>(json), null, _catalog, null);
            return snapshot;
        }

        public static IEnumerable<TestCaseData> Chain()
        {
            foreach (ImbueElement element in new[] { ImbueElement.Fire, ImbueElement.Ice, ImbueElement.Lightning, ImbueElement.Toxic })
            {
                string token = GemImbuingRules.GetElementToken(element);
                yield return new TestCaseData(element, "{'imbue':{'element':'" + token + "'}}", 0, "{'imbue':{'element':'" + token + "'}}")
                    .SetName($"Chain_{element}_Socketless");
                yield return new TestCaseData(element,
                    "{'gemSocketCount':1,'gems':[{'instanceId':'" + Id(7) + "','lootId':'" + Fortitude + "','origin':'town'}],'imbue':{'element':'" + token + "'}}", 1,
                    "{'gemSocketCount':1,'gems':['" + Fortitude + "'],'imbue':{'element':'" + token + "'}}")
                    .SetName($"Chain_{element}_WithSocketAndGem");
            }
        }

        [TestCaseSource(nameof(Chain))]
        public void Chain_BackendDocument_LocalSave_Admission_Record_ExtractionPayload_KeepTheImbuedNecklaceUnchanged(
            ImbueElement element, string stored, int sockets, string extracted)
        {
            // Backend document -> local cache.
            LocalProfileSnapshot hydrated = Hydrate(Document(stored), out bool ok);
            Assert.That(ok, Is.True, "The backend document of an imbued necklace hydrates.");
            EquipmentInstance original = hydrated.PreparedEquipment.GetInstance(EquipmentSlot.Necklace);
            Assert.That(original.Imbue, Is.EqualTo(new EquipmentImbue(element)));
            Assert.That(original.GemSocketCount, Is.EqualTo(sockets));
            Assert.That(original.ArmorUpgradeLevel, Is.Zero);

            // Local save -> load (schema 20).
            string saved = LocalProfileSaveCodec.Encode(hydrated);
            JToken savedModifiers = JObject.Parse(saved)["preparedEquipment"]["necklace"]["instance"]["modifiers"];
            Assert.That(((JObject)savedModifiers).ContainsKey("upgradeLevel"), Is.False, "The save never invents a level for the necklace.");
            Assert.That(savedModifiers["imbue"].ToString(Formatting.None), Is.EqualTo(Quote(ImbueJson(element))));
            Assert.That(LocalProfileSaveCodec.TryDecode(saved, Profile, _catalog, out LocalProfileSnapshot loaded, out _, out string error), Is.True, error);
            EquipmentInstance afterSave = loaded.PreparedEquipment.GetInstance(EquipmentSlot.Necklace);
            Assert.That(afterSave, Is.EqualTo(original));
            Assert.That(LocalProfileSaveCodec.Encode(loaded), Is.EqualTo(saved), "Saving what was loaded changes nothing.");

            // Admission data from the reservation, then through the admission token.
            Assert.That(RaidCode.TryParse("123456", out RaidCode code), Is.True);
            var reservation = new PendingLoadoutReservation(Guid.NewGuid().ToString("N"), new List<StashItem>(), loaded.PreparedEquipment);
            Assert.That(RaidAdmissionData.TryCreate(code, Profile, reservation, ProgressionBalanceDefaults.InitialCharacterAttributeState, 1, 0, 0,
                out RaidAdmissionData admission), Is.True);
            Assert.That(RaidAdmissionDataCodec.TryEncode(admission, out byte[] token), Is.True);
            Assert.That(RaidAdmissionDataCodec.TryDecode(token, _catalog, out RaidAdmissionData decoded), Is.True, "The token decodes.");

            EquipmentUnitNetworkData record = RecordOf(admission);
            Assert.That(record.IsEmpty, Is.False);
            Assert.That(RecordOf(decoded), Is.EqualTo(record), "The admission token carries the same record.");
            Assert.That(record.TryResolve(GemSocketPieceKind.Necklace, _catalog, out GemSocketSet resolved, out int level, out EquipmentImbue imbue, out error), Is.True, error);
            Assert.That(imbue, Is.EqualTo(new EquipmentImbue(element)));
            Assert.That(resolved.Count, Is.EqualTo(sockets));
            Assert.That(level, Is.Zero);

            // Extraction: slot indices and words -> prepared equipment -> the result body.
            int necklaceSlot = Array.IndexOf(ExtractionPayloadBuilder.SlotOrder, EquipmentSlot.Necklace);
            Assert.That(necklaceSlot, Is.GreaterThanOrEqualTo(0));
            var slotIndices = new int[ExtractionPayloadBuilder.SlotCount];
            for (int index = 0; index < slotIndices.Length; index++) slotIndices[index] = -1;
            var slotWords = new int[ExtractionPayloadBuilder.SlotWordCount];
            Assert.That(_catalog.TryGetIndex(Vitality, out slotIndices[necklaceSlot]), Is.True);
            slotWords[necklaceSlot * 2] = record.Word0;
            slotWords[necklaceSlot * 2 + 1] = record.Word1;
            Assert.That(ExtractionPayloadBuilder.TryBuildPrepared(_catalog, slotIndices, slotWords, out PreparedEquipmentLoadout prepared), Is.True,
                "The extraction decodes the imbued necklace record.");
            EquipmentInstance back = prepared.GetInstance(EquipmentSlot.Necklace);
            Assert.That(back.Imbue, Is.EqualTo(new EquipmentImbue(element)));
            Assert.That(back.GemSocketCount, Is.EqualTo(sockets));

            JObject body = JObject.Parse(InventoryRequestJson.Encode(ResultRequest(prepared)));
            JToken necklace = body["preparedEquipment"]["necklace"];
            Assert.That(JToken.DeepEquals(necklace, JObject.Parse(Quote("{'lootId':'vitality_necklace','modifiers':" + extracted + "}"))), Is.True, necklace.ToString());
            Assert.That(((JObject)necklace["modifiers"]).ContainsKey("upgradeLevel"), Is.False);
        }

        [Test]
        public void TheExtractionOwner_BelowSchema6_IsRejectedExplicitly_ForAnImbuedNecklace_AndSchema6HoldsIt()
        {
            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Necklace, default, 0, new EquipmentImbue(ImbueElement.Fire), _catalog,
                out EquipmentUnitNetworkData record, out string error), Is.True, error);
            int slot = Array.IndexOf(ExtractionPayloadBuilder.SlotOrder, EquipmentSlot.Necklace);
            var indices = new int[ExtractionPayloadBuilder.SlotCount];
            for (int index = 0; index < indices.Length; index++) indices[index] = -1;
            var words = new int[ExtractionPayloadBuilder.SlotWordCount];
            Assert.That(_catalog.TryGetIndex(Vitality, out indices[slot]), Is.True);
            words[slot * 2] = record.Word0;
            words[slot * 2 + 1] = record.Word1;
            Assert.That(ExtractionPayloadBuilder.TryBuildPrepared(_catalog, indices, words, out PreparedEquipmentLoadout prepared), Is.True);

            foreach (int schema in new[] { 3, 4, 5 })
            {
                Assert.That(ExtractionPayloadBuilder.TryRequireOwnerSchema(new List<StashItem>(), prepared, schema, out error), Is.False, $"schema {schema}");
                Assert.That(error, Does.Contain("imbuing").And.Contain("6"));
            }

            Assert.That(ExtractionPayloadBuilder.TryRequireOwnerSchema(new List<StashItem>(), prepared, 6, out error), Is.True, error);
        }

        [Test]
        public void ANecklaceTheBackendDocumentGivesWithAnArmorLevel_IsRejectedByHydration_EvenWithAnImbuing()
        {
            Hydrate(Document("{'upgradeLevel':0,'imbue':" + Quote(ImbueJson(ImbueElement.Fire)) + "}"), out bool ok);

            Assert.That(ok, Is.False, "A necklace never carries an armor level.");
        }

        [Test]
        public void LocalSave_APendingReservationKeepsTheImbuingOfTheNecklaceToo()
        {
            var necklace = new EquipmentInstance(Id(5), null, 0, default, new EquipmentImbue(ImbueElement.Lightning), GemSocketPieceKind.Necklace);
            var prepared = new PreparedEquipmentLoadout(new LootId("rapier"), default, necklace: Vitality, necklaceInstance: necklace,
                mainAInstance: new EquipmentInstance(Id(6), null));
            var snapshot = new LocalProfileSnapshot { ProfileId = Profile, InventorySchemaVersion = 7 };
            snapshot.PendingReservation = new PendingLoadoutReservation("reservation-necklace", new List<StashItem>(), prepared);

            Assert.That(LocalProfileSaveCodec.TryDecode(LocalProfileSaveCodec.Encode(snapshot), Profile, _catalog, out LocalProfileSnapshot loaded, out _, out string error),
                Is.True, error);

            Assert.That(loaded.PendingReservation.PreparedEquipment.GetInstance(EquipmentSlot.Necklace), Is.EqualTo(necklace));
        }

        [Test]
        public void LocalSave_AnImbuedNecklaceInTheLoadoutAndTheStash_RoundTripsToo()
        {
            var imbued = new EquipmentInstance(Id(5), null, 0, default, new EquipmentImbue(ImbueElement.Ice), GemSocketPieceKind.Necklace);
            var socketed = new EquipmentInstance(Id(6), null, 0, Sockets(1), new EquipmentImbue(ImbueElement.Toxic));
            var snapshot = new LocalProfileSnapshot { ProfileId = Profile, InventorySchemaVersion = 7 };
            snapshot.Loadout.Add(new StashItem(Vitality, 1, 0, imbued));
            snapshot.Stash.Add(new StashItem(new LootId("arcane_necklace"), 1, 3, socketed));

            Assert.That(LocalProfileSaveCodec.TryDecode(LocalProfileSaveCodec.Encode(snapshot), Profile, _catalog, out LocalProfileSnapshot loaded, out _, out string error),
                Is.True, error);

            Assert.That(loaded.Loadout, Has.Count.EqualTo(1));
            Assert.That(loaded.Loadout[0].Instance, Is.EqualTo(imbued));
            Assert.That(loaded.Stash, Has.Count.EqualTo(1));
            Assert.That(loaded.Stash[0].Instance, Is.EqualTo(socketed));
        }

        // ---- the admission ticket and the mapper ------------------------------------------------------------------------------------

        private static string RawTicket(string items, string prepared)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string json = "{\"characterId\":\"profile\",\"raidCode\":\"123456\",\"reservationId\":\"" + ReservationId + "\"," +
                "\"issuedAt\":" + now + ",\"expiresAt\":" + (now + 600) + ",\"snapshot\":{\"level\":1,\"experience\":0," + Attributes +
                ",\"items\":[" + items + "],\"preparedEquipment\":{" + prepared + "}}}";
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_') + "." + new string('0', 64);
        }

        private static string Item(string lootId, string modifiers) =>
            "{\"lootId\":\"" + lootId + "\",\"amount\":1" + (modifiers != null ? ",\"modifiers\":" + modifiers : "") + "}";

        private static string NecklaceSlot(string modifiers) =>
            "\"weaponSlot1\":\"arming_sword\",\"necklace\":{\"lootId\":\"vitality_necklace\"" + (modifiers != null ? ",\"modifiers\":" + modifiers : "") + "}";

        private bool Admit(string items, string prepared, out RaidAdmissionData admission)
        {
            admission = default;
            return AuthoritativeRaidAdmissionTicketCodec.TryDecode(RawTicket(items, prepared), out var ticket) &&
                ticket.TryToRaidAdmissionData(out admission, default, _catalog);
        }

        [TestCase("{'imbue':{'element':'FIRE'}}", 0)]
        [TestCase("{'gemSocketCount':1,'gems':['GEM_FORTITUDE_FRAGMENT'],'imbue':{'element':'TOXIC'}}", 1)]
        [TestCase("{'gemSocketCount':1,'gems':[null],'imbue':{'element':'ICE'}}", 1)]
        public void TheAdmissionTicket_AdmitsAnImbuedNecklace_AsTheNinthSlotAndAsABackpackUnit_WithItsRecord(string modifiers, int sockets)
        {
            modifiers = Quote(modifiers);
            string expectedElement = (string)JObject.Parse(modifiers)["imbue"]["element"];

            // Prepared in the necklace slot.
            Assert.That(Admit("", NecklaceSlot(modifiers), out RaidAdmissionData admission), Is.True, "slot");
            Assert.That(admission.TryProjectLoadout(_catalog, 30, out _, out LootEntry[] equipment, out string error), Is.True, error);
            LootEntry prepared = admission.ReservedLoadout[admission.GetEntryIndexPlusOne(EquipmentSlot.Necklace) - 1];
            AssertRecord(prepared, expectedElement, sockets, "slot");
            Assert.That(equipment, Has.Some.Matches<LootEntry>(entry => entry.LootId == Vitality), "The necklace is among the prepared units.");

            // Carried in the backpack.
            Assert.That(Admit(Item("vitality_necklace", modifiers), "\"weaponSlot1\":\"arming_sword\"", out admission), Is.True, "backpack");
            Assert.That(admission.TryProjectLoadout(_catalog, 30, out LootEntry[] backpack, out _, out error), Is.True, error);
            Assert.That(backpack, Has.Length.EqualTo(1));
            AssertRecord(backpack[0], expectedElement, sockets, "backpack");
        }

        private void AssertRecord(in LootEntry entry, string expectedElement, int sockets, string where)
        {
            Assert.That(entry.TryToUnitRecord(Def("vitality_necklace"), _catalog, out EquipmentUnitNetworkData record, out string error), Is.True, $"{where}: {error}");
            Assert.That(record.TryResolve(GemSocketPieceKind.Necklace, _catalog, out GemSocketSet resolved, out int level, out EquipmentImbue imbue, out error), Is.True, error);
            Assert.That(GemImbuingRules.GetElementToken(imbue.Element), Is.EqualTo(expectedElement), where);
            Assert.That(resolved.Count, Is.EqualTo(sockets), where);
            Assert.That(level, Is.Zero, where);
        }

        [TestCase("{'upgradeLevel':0,'imbue':{'element':'FIRE'}}")]
        [TestCase("{'upgradeLevel':1}")]
        [TestCase("{'gemSocketCount':2,'gems':[null,null],'imbue':{'element':'FIRE'}}")]
        [TestCase("{'gemSocketCount':0,'gems':[],'imbue':{'element':'FIRE'}}")]
        [TestCase("{'imbue':{'element':'WIND'}}")]
        [TestCase("{'imbue':{'element':'FIRE','level':2}}")]
        [TestCase("{'primary':{'attribute':'strength','grade':'E'},'imbue':{'element':'FIRE'}}")]
        public void TheAdmissionTicket_RefusesANecklaceBlockOutsideItsContract_InTheSlotAndInTheBackpack(string modifiers)
        {
            modifiers = Quote(modifiers);

            bool asSlot = Admit("", NecklaceSlot(modifiers), out RaidAdmissionData admission) && admission.TryProjectLoadout(_catalog, 30, out _, out _, out _);
            bool asUnit = Admit(Item("vitality_necklace", modifiers), "\"weaponSlot1\":\"arming_sword\"", out admission) &&
                admission.TryProjectLoadout(_catalog, 30, out _, out _, out _);

            Assert.That(asSlot, Is.False, "slot");
            Assert.That(asUnit, Is.False, "backpack");
        }

        [Test]
        public void TheMapper_ProjectsAnImbuedNecklaceBoundToItsOwnKind_WithoutACatalog()
        {
            foreach (string modifiers in new[] { Quote("{'imbue':{'element':'LIGHTNING'}}"), Quote("{'gemSocketCount':1,'gems':[null],'imbue':{'element':'LIGHTNING'}}") })
            {
                var dto = JsonConvert.DeserializeObject<AuthoritativeRaidAdmissionSnapshotDto>("{\"level\":1,\"experience\":0," + Attributes +
                    ",\"items\":[],\"preparedEquipment\":{" + NecklaceSlot(modifiers) + "}}");

                Assert.That(RaidAdmissionSnapshotMapper.TryProject(dto, out _, out _, out _, out PreparedEquipmentLoadout projected), Is.True, modifiers);

                EquipmentInstance necklace = projected.GetInstance(EquipmentSlot.Necklace);
                Assert.That(projected.Necklace, Is.EqualTo(Vitality));
                Assert.That(necklace.Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Lightning)), modifiers);
                Assert.That(necklace.PieceKind, Is.EqualTo(GemSocketPieceKind.Necklace), "Never a shield or a Chest.");
                Assert.That(necklace.ArmorUpgradeLevel, Is.Zero);
            }
        }

        // ---- the Raid entry binds to the necklace template only ---------------------------------------------------------------------

        [Test]
        public void ANecklaceEntry_BindsToItsRecord_ThroughEveryShapeItIsBuiltWith()
        {
            LootDefinition definition = Def("vitality_necklace");
            var imbue = new EquipmentImbue(ImbueElement.Fire);
            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Necklace, default, 0, imbue, _catalog, out EquipmentUnitNetworkData expected, out string error),
                Is.True, error);

            // Built with its own kind, from its instance, and with the shield wire shape the ticket reads `{ imbue }` as.
            var entries = new[]
            {
                new LootEntry(Vitality, 1, imbue: imbue, pieceKind: GemSocketPieceKind.Necklace),
                LootEntry.ForInstance(Vitality, new EquipmentInstance(null, null, 0, default, imbue, GemSocketPieceKind.Necklace)),
                new LootEntry(Vitality, 1, imbue: imbue, pieceKind: GemSocketPieceKind.Shield)
            };
            foreach (LootEntry entry in entries)
            {
                Assert.That(entry.TryToUnitRecord(definition, _catalog, out EquipmentUnitNetworkData record, out error), Is.True, error);
                Assert.That(record, Is.EqualTo(expected));
            }

            Assert.That(entries[1].TryToEquipmentInstance(definition, _catalog, out EquipmentInstance instance, out error), Is.True, error);
            Assert.That(instance.Imbue, Is.EqualTo(imbue));
            Assert.That(instance.PieceKind, Is.EqualTo(GemSocketPieceKind.Necklace));
        }

        [Test]
        public void AnArmorShapedImbuingEntry_NeverBindsToANecklace_AndANecklaceShapeNeverBindsToArmor()
        {
            var imbue = new EquipmentImbue(ImbueElement.Fire);

            Assert.That(new LootEntry(Vitality, 1, imbue: imbue, pieceKind: GemSocketPieceKind.Chest).TryToUnitRecord(Def("vitality_necklace"), _catalog, out _, out string error),
                Is.False, "The armor shape { upgradeLevel, imbue } is not the necklace shape.");
            Assert.That(error, Does.Contain("armor shape"));
            Assert.That(new LootEntry(Vitality, 1, imbue: imbue, pieceKind: GemSocketPieceKind.Necklace).TryToUnitRecord(Def("heavy_armor_helmet"), _catalog, out _, out _),
                Is.False, "A necklace-shaped imbuing never binds to an armor piece.");
        }

        [Test]
        public void TheAdmissionToken_KeepsAnImbuedNecklaceUnitAsTheWireShapeItCameIn()
        {
            var imbue = new EquipmentImbue(ImbueElement.Ice);
            var entries = new[]
            {
                new LootEntry(new LootId("arming_sword"), 1, isEquipmentUnit: true),
                LootEntry.ForInstance(Vitality, new EquipmentInstance(null, null, 0, default, imbue, GemSocketPieceKind.Necklace))
            };
            RaidCode.TryParse("123456", out RaidCode code);
            var indices = new int[EquipmentSlotRules.AllSlots.Length];
            indices[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetAMainHand)] = 1;
            indices[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.Necklace)] = 2;
            var data = new RaidAdmissionData(code, new ProfileId("profile"), ReservationId, entries, ProgressionBalanceDefaults.InitialCharacterAttributeState, indices);

            Assert.That(RaidAdmissionDataCodec.TryEncode(data, out byte[] token), Is.True);
            Assert.That(token[0], Is.EqualTo(14), "A unit with an imbuing needs the version of the imbuing.");
            Assert.That(RaidAdmissionDataCodec.TryDecode(token, _catalog, out RaidAdmissionData decoded), Is.True);
            Assert.That(decoded.TryProjectLoadout(_catalog, 30, out _, out LootEntry[] equipment, out string error), Is.True, error);
            LootEntry necklace = System.Linq.Enumerable.Single(equipment, entry => entry.LootId == Vitality);
            Assert.That(necklace.Imbue, Is.EqualTo(imbue));
            Assert.That(necklace.TryToUnitRecord(Def("vitality_necklace"), _catalog, out EquipmentUnitNetworkData record, out error), Is.True, error);
            Assert.That(record.Imbue, Is.EqualTo(imbue));
            Assert.That(record.Word0, Is.Zero);
        }

        // ---- helpers -------------------------------------------------------------------------------------------------------------

        private EquipmentUnitNetworkData RecordOf(in RaidAdmissionData admission)
        {
            int entry = admission.GetEntryIndexPlusOne(EquipmentSlot.Necklace);
            Assert.That(entry, Is.GreaterThan(0), "The admission data references the necklace.");
            LootEntry loot = admission.ReservedLoadout[entry - 1];
            Assert.That(loot.LootId, Is.EqualTo(Vitality));
            Assert.That(loot.TryToUnitRecord(Def("vitality_necklace"), _catalog, out EquipmentUnitNetworkData record, out string error), Is.True, error);
            return record;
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
