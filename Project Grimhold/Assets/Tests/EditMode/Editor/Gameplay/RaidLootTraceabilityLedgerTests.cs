#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using Grimhold.Backend;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

namespace Tests.EditMode.Gameplay
{
    /// <summary>
    /// Stage 6 TDD (US-102 / TASK-383, Doc 07 §§6-7): runner-scoped State Authority traceability ledger,
    /// Duo acquisition conservation, 3-tier FIFO priority, equipment/socketed/loose gem tracking,
    /// extraction payload wire serialization, and fail-closed Host Migration reset.
    /// </summary>
    public sealed class RaidLootTraceabilityLedgerTests
    {
        private const string CatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";
        private static readonly ProfileId PlayerA = new("aaaaaaaaaaaaaaaaaaaaaaaa");
        private static readonly ProfileId PlayerB = new("bbbbbbbbbbbbbbbbbbbbbbbb");
        private const string RaidId = "raid-102-stage6";
        private const string PriorRaidId = "raid-099-prior";
        private const string WeaponId = "sword_iron_01";
        private const string ShieldId = "shield_wood_01";
        private const string ResourceId = "RES_WITHERED_BONE";
        private const string GemId = "GEM_FORTITUDE_FRAGMENT";
        private const string SocketGemId = "GEM_SWIFTNESS_FRAGMENT";

        private LootDefinitionCatalog _catalog;

        [SetUp]
        public void SetUp()
        {
            _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(CatalogPath);
            Assert.That(_catalog, Is.Not.Null);
        }

        private LootDefinitionCatalog CatalogOrFallback(out LootDefinitionCatalog catalog, out int weaponIdx, out int boneIdx, out int gemIdx, out int socketGemIdx)
        {
            catalog = _catalog;
            Assert.That(catalog.TryGetIndex(new LootId(ResourceId), out boneIdx), Is.True, $"Missing {ResourceId}");
            Assert.That(catalog.TryGetIndex(new LootId(GemId), out gemIdx), Is.True, $"Missing {GemId}");
            Assert.That(catalog.TryGetIndex(new LootId(SocketGemId), out socketGemIdx), Is.True, $"Missing {SocketGemId}");

            weaponIdx = -1;
            for (int i = 0; i < catalog.DefinitionCount; i++)
            {
                if (catalog.TryGetByIndex(i, out LootDefinition def) && def != null && def.Category == LootCategory.Weapon)
                {
                    weaponIdx = i;
                    break;
                }
            }
            Assert.That(weaponIdx, Is.GreaterThanOrEqualTo(0), "Expected at least one Weapon definition in catalog.");
            return catalog;
        }

        private static LootDefinition FirstWeaponDefinition(LootDefinitionCatalog catalog, out int catalogIndex)
        {
            for (int i = 0; i < catalog.DefinitionCount; i++)
            {
                if (catalog.TryGetByIndex(i, out LootDefinition def) && def != null && def.Category == LootCategory.Weapon)
                {
                    catalogIndex = i;
                    return def;
                }
            }
            catalogIndex = -1;
            return null;
        }

        [Test]
        public void AdmissionV8_SeedsStackablesEquipmentAndInstalledGemTraceabilities_AndFallsBackFailClosedOnLegacy()
        {
            CatalogOrFallback(out _, out int weaponIdx, out int boneIdx, out _, out int socketGemIdx);
            LootDefinition weaponDef = FirstWeaponDefinition(_catalog, out _);

            LootTraceability swordTrace = LootTraceability.CreateDungeon(PriorRaidId, PlayerA.Value)
                .MarkFirstExtraction(PriorRaidId, PlayerA.Value);
            LootTraceability gemTrace = LootTraceability.CreateTown(PlayerA.Value);

            LootTraceabilityLot[] admittedLots =
            {
                new(2, LootTraceability.CreateTown(PlayerA.Value).MarkFirstExtraction(PriorRaidId, PlayerA.Value)),
                new(3, LootTraceability.CreateTown(PlayerA.Value))
            };

            LootDefinition socketGemDef = null;
            Assert.That(_catalog.TryGet(SocketGemId, out socketGemDef) && socketGemDef != null, Is.True);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, 2, out GemSocketSet sockets, out string err), Is.True, err);
            Assert.That(GemInstance.TryCreate("cccccccccccccccccccccccc", GemOrigin.Town, GemType.None, gemTrace, out GemInstance gemInst, out err), Is.True, err);
            Assert.That(sockets.TryInstall(socketGemDef, gemInst, out sockets, out WeaponGemInstallFailure installFailure), Is.True, installFailure.ToString());
            Assert.That(WeaponInstanceModifiers.TryCreate(
                default, default, weaponDef.WeaponDefinition.NaturalScalingAttribute, sockets, out WeaponInstanceModifiers mods, out err), Is.True, err);
            var preparedEq = default(PreparedEquipmentLoadout).With(
                EquipmentSlot.WeaponSetAMainHand,
                weaponDef.LootId,
                new EquipmentInstance("dddddddddddddddddddddddd", mods, traceability: swordTrace));

            var snapshotDto = new AuthoritativeRaidAdmissionSnapshotDto
            {
                level = 1,
                experience = 0,
                characterAttributes = new CharacterAttributeStateDto { vitality = 10, resistance = 10, strength = 10, dexterity = 10, intelligence = 10, luck = 10 },
                preparedAbilities = new PreparedAbilitiesDto(),
                items = new[]
                {
                    new LootEntryDto
                    {
                        lootId = ResourceId,
                        amount = 5,
                        lots = LootTraceabilityLotData.FromLots(admittedLots)
                    },
                    new LootEntryDto
                    {
                        lootId = weaponDef.LootId.Value,
                        amount = 1,
                        modifiers = WeaponInstanceModifiersData.FromModifiers(mods, includeGemIdentity: false),
                        traceability = LootTraceabilityData.FromTraceability(swordTrace),
                        gemTraceabilities = new[] { LootTraceabilityData.FromTraceability(gemTrace), null }
                    }
                },
                preparedEquipment = new PreparedEquipmentDto
                {
                    Definitions = new PreparedEquipmentData { weaponSlot1 = weaponDef.LootId.Value },
                    Units = new Dictionary<EquipmentSlot, WeaponInstanceModifiersData>
                    {
                        [EquipmentSlot.WeaponSetAMainHand] = WeaponInstanceModifiersData.FromModifiers(mods, includeGemIdentity: false)
                    },
                    Traceabilities = new Dictionary<EquipmentSlot, LootTraceabilityData>
                    {
                        [EquipmentSlot.WeaponSetAMainHand] = LootTraceabilityData.FromTraceability(swordTrace)
                    },
                    GemTraceabilities = new Dictionary<EquipmentSlot, LootTraceabilityData[]>
                    {
                        [EquipmentSlot.WeaponSetAMainHand] = new[] { LootTraceabilityData.FromTraceability(gemTrace), null }
                    }
                }
            };

            Assert.That(RaidAdmissionSnapshotMapper.TryProject(
                snapshotDto, out _, out _, out LootEntry[] projectedItems, out PreparedEquipmentLoadout projectedEq, _catalog), Is.True);
            AdmittedTraceabilityEntry[] carriedTrace = RaidAdmissionSnapshotMapper.ProjectCarriedTraceability(snapshotDto);
            Assert.That(carriedTrace.Length, Is.EqualTo(3));

            var ledger = new RaidLootTraceabilityLedger(RaidId);
            RaidParticipantId.TryCreate(1, out RaidParticipantId partA);
            var playerEntityA = new EntityId(101);
            ledger.SeedAdmittedPlayer(playerEntityA, PlayerA, partA, new[] { projectedItems[0] }, projectedEq, carriedTrace, _catalog);

            var rawItems = new List<StashItem> { new(new LootId(ResourceId), 5) };
            Assert.That(ledger.ResolveExtractionPayload(
                playerEntityA, PlayerA, _catalog, rawItems, projectedEq,
                out List<StashItem> enrichedItems, out PreparedEquipmentLoadout enrichedPrepared), Is.True);

            Assert.That(enrichedItems.Count, Is.EqualTo(1));
            Assert.That(enrichedItems[0].TraceabilityLots, Is.EqualTo(admittedLots));
            EquipmentInstance eqInst = enrichedPrepared.GetInstance(EquipmentSlot.WeaponSetAMainHand);
            Assert.That(eqInst, Is.Not.Null);
            Assert.That(eqInst.Traceability, Is.EqualTo(swordTrace));
            Assert.That(eqInst.Modifiers.Value.TryGetGemSocket(0, out WeaponGemSocket outSocket), Is.True);
            Assert.That(outSocket.TryGetTraceability(out LootTraceability outGemTrace), Is.True);
            Assert.That(outGemTrace, Is.EqualTo(gemTrace));

            // Fail-closed legacy snapshot without lots/traceability
            var legacyLedger = new RaidLootTraceabilityLedger(RaidId);
            var unseededRaw = new List<StashItem> { new(new LootId(ResourceId), 2) };
            Assert.That(legacyLedger.ResolveExtractionPayload(
                new EntityId(999), PlayerA, _catalog, unseededRaw, default,
                out List<StashItem> failClosedItems, out _), Is.True);
            Assert.That(failClosedItems[0].TraceabilityLots.Count, Is.EqualTo(1));
            Assert.That(failClosedItems[0].TraceabilityLots[0].Traceability.Origin, Is.EqualTo("town"));
        }

        [Test]
        public void DuoHandoff_DungeonPickupDropAndTeammatePickup_PreservesOriginalAcquirerAndRunId()
        {
            CatalogOrFallback(out _, out _, out int boneIdx, out _, out _);
            var ledger = new RaidLootTraceabilityLedger(RaidId);
            RaidParticipantId.TryCreate(1, out RaidParticipantId partA);
            RaidParticipantId.TryCreate(2, out RaidParticipantId partB);
            var playerAEntity = new EntityId(101);
            var playerBEntity = new EntityId(102);
            var chestEntity = new EntityId(201);
            var pickupEntity = new EntityId(301);

            ledger.RegisterPlayerEntity(playerAEntity, PlayerA, partA);
            ledger.RegisterPlayerEntity(playerBEntity, PlayerB, partB);

            // Natural chest spawn (unacquired dungeon) -> Player A loots -> Drop to pickup -> Player B loots
            ledger.RecordDungeonStackableSpawn(RaidTraceabilityOwnerKey.Container(chestEntity), boneIdx, 4);
            Assert.That(ledger.TransferStackable(
                RaidTraceabilityOwnerKey.Container(chestEntity),
                RaidTraceabilityOwnerKey.PlayerBackpack(playerAEntity),
                boneIdx, 4), Is.True);

            Assert.That(ledger.TransferStackable(
                RaidTraceabilityOwnerKey.PlayerBackpack(playerAEntity),
                RaidTraceabilityOwnerKey.Pickup(pickupEntity),
                boneIdx, 2), Is.True);

            Assert.That(ledger.TransferStackable(
                RaidTraceabilityOwnerKey.Pickup(pickupEntity),
                RaidTraceabilityOwnerKey.PlayerBackpack(playerBEntity),
                boneIdx, 2), Is.True);

            var expected = LootTraceability.CreateDungeon(RaidId, PlayerA.Value);
            Assert.That(ledger.ResolveExtractionPayload(
                playerBEntity, PlayerB, _catalog, new[] { new StashItem(new LootId(ResourceId), 2) }, default,
                out List<StashItem> playerBItems, out _), Is.True);
            Assert.That(playerBItems[0].TraceabilityLots.Count, Is.EqualTo(1));
            Assert.That(playerBItems[0].TraceabilityLots[0].Traceability, Is.EqualTo(expected));
            Assert.That(playerBItems[0].TraceabilityLots[0].Amount, Is.EqualTo(2));
        }

        [Test]
        public void MixedStackConsumeAndDrop_FollowsDoc07ThreeTierFifoPriority()
        {
            CatalogOrFallback(out _, out _, out int boneIdx, out _, out _);
            var ledger = new RaidLootTraceabilityLedger(RaidId);
            RaidParticipantId.TryCreate(1, out RaidParticipantId partA);
            var playerAEntity = new EntityId(101);
            var pickupEntity = new EntityId(301);
            var chestEntity = new EntityId(201);

            LootTraceability dungeon = LootTraceability.CreateDungeon(RaidId, PlayerA.Value);
            LootTraceability extracted = LootTraceability.CreateTown(PlayerA.Value).MarkFirstExtraction(PriorRaidId, PlayerA.Value);
            LootTraceability town = LootTraceability.CreateTown(PlayerA.Value);

            var carried = new[]
            {
                new AdmittedTraceabilityEntry(
                    new LootId(ResourceId),
                    new[] { new LootTraceabilityLot(2, town), new LootTraceabilityLot(1, extracted) })
            };
            ledger.SeedAdmittedPlayer(playerAEntity, PlayerA, partA,
                new[] { new LootEntry(new LootId(ResourceId), 3) }, default, carried, _catalog);

            // Add 2 unextracted Dungeon units from chest -> mixed stack of 5
            ledger.RecordDungeonStackableSpawn(RaidTraceabilityOwnerKey.Container(chestEntity), boneIdx, 2);
            Assert.That(ledger.TransferStackable(
                RaidTraceabilityOwnerKey.Container(chestEntity),
                RaidTraceabilityOwnerKey.PlayerBackpack(playerAEntity),
                boneIdx, 2), Is.True);

            // Drop/consume 3 units: Tier 0 extracted (1) + Tier 1 town unextracted (2) leave first, leaving 2 Dungeon!
            Assert.That(ledger.TransferStackable(
                RaidTraceabilityOwnerKey.PlayerBackpack(playerAEntity),
                RaidTraceabilityOwnerKey.Pickup(pickupEntity),
                boneIdx, 2), Is.True);
            Assert.That(ledger.ConsumeStackable(RaidTraceabilityOwnerKey.PlayerBackpack(playerAEntity), boneIdx, 1), Is.True);

            Assert.That(ledger.ResolveExtractionPayload(
                playerAEntity, PlayerA, _catalog, new[] { new StashItem(new LootId(ResourceId), 2) }, default,
                out List<StashItem> remainingItems, out _), Is.True);
            Assert.That(remainingItems[0].TraceabilityLots.Count, Is.EqualTo(1));
            Assert.That(remainingItems[0].TraceabilityLots[0], Is.EqualTo(new LootTraceabilityLot(2, dungeon)));
        }

        [Test]
        public void EquipmentAndSocketedGemAndLooseGem_PreserveIndependentTraceabilityAcrossEquipCorpseAndExtractionWire()
        {
            CatalogOrFallback(out _, out int weaponIdx, out _, out int gemIdx, out int socketGemIdx);
            LootDefinition weaponDef = FirstWeaponDefinition(_catalog, out _);

            var ledger = new RaidLootTraceabilityLedger(RaidId);
            RaidParticipantId.TryCreate(1, out RaidParticipantId partA);
            RaidParticipantId.TryCreate(2, out RaidParticipantId partB);
            var playerAEntity = new EntityId(101);
            var playerBEntity = new EntityId(102);
            var chestEntity = new EntityId(201);
            var corpseEntity = new EntityId(401);

            // Player A enters with 1 Town loose gem (GEM_SWIFTNESS_FRAGMENT) and 1 empty 2-socket chest weapon
            LootTraceability townGemTrace = LootTraceability.CreateTown(PlayerA.Value);
            var carried = new[]
            {
                new AdmittedTraceabilityEntry(
                    new LootId(SocketGemId),
                    unitTraceability: townGemTrace)
            };
            ledger.SeedAdmittedPlayer(playerAEntity, PlayerA, partA,
                new[] { new LootEntry(new LootId(SocketGemId), 1) }, default, carried, _catalog);
            ledger.RegisterPlayerEntity(playerBEntity, PlayerB, partB);

            // Chest spawns a 2-socket dungeon weapon + a loose dungeon gem (GEM_FORTITUDE_FRAGMENT)
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, 2, out GemSocketSet emptySockets, out string err), Is.True, err);
            Assert.That(WeaponInstanceModifiers.TryCreate(
                default, default, weaponDef.WeaponDefinition.NaturalScalingAttribute, emptySockets, out WeaponInstanceModifiers preMods, out err), Is.True, err);
            Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(
                preMods, weaponDef.WeaponDefinition.NaturalScalingAttribute, _catalog, out EquipmentUnitNetworkData preRecord, out err), Is.True, err);
            ledger.RecordDungeonUnitSpawn(RaidTraceabilityOwnerKey.Container(chestEntity), weaponIdx, preRecord);
            ledger.RecordDungeonStackableSpawn(RaidTraceabilityOwnerKey.Container(chestEntity), gemIdx, 1);

            // Player A loots weapon + loose gem
            Assert.That(ledger.TransferUnit(
                RaidTraceabilityOwnerKey.Container(chestEntity),
                RaidTraceabilityOwnerKey.PlayerBackpack(playerAEntity),
                weaponIdx, preRecord, preRecord), Is.True);
            Assert.That(ledger.TransferStackable(
                RaidTraceabilityOwnerKey.Container(chestEntity),
                RaidTraceabilityOwnerKey.PlayerBackpack(playerAEntity),
                gemIdx, 1, isGem: true), Is.True);

            // Player A sockets Town gem (SocketGemId) into socket 0 of Dungeon weapon in backpack
            LootDefinition socketGemDef = null;
            Assert.That(_catalog.TryGet(SocketGemId, out socketGemDef) && socketGemDef != null, Is.True);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, 2, out GemSocketSet postSockets, out err), Is.True, err);
            Assert.That(postSockets.TryInstall(socketGemDef, default, out postSockets, out WeaponGemInstallFailure installFailure), Is.True, installFailure.ToString());
            Assert.That(WeaponInstanceModifiers.TryCreate(
                default, default, weaponDef.WeaponDefinition.NaturalScalingAttribute, postSockets, out WeaponInstanceModifiers postMods, out err), Is.True, err);
            Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(
                postMods, weaponDef.WeaponDefinition.NaturalScalingAttribute, _catalog, out EquipmentUnitNetworkData postRecord, out err), Is.True, err);

            Assert.That(ledger.RecordSocketGem(
                playerAEntity, socketGemIdx, weaponIdx, preRecord, postRecord, installedSocketIndex: 0), Is.True);

            // Player A equips weapon into SetA MainHand, dies -> Corpse, Player B loots weapon + loose gem from corpse
            Assert.That(ledger.RecordEquipFromBackpack(playerAEntity, weaponIdx, EquipmentSlot.WeaponSetAMainHand, postRecord), Is.True);
            Assert.That(ledger.TransferCorpse(playerAEntity, corpseEntity,
                new[] { new LootEntry(weaponDef.LootId, 1, postMods), new LootEntry(new LootId(GemId), 1) }, _catalog), Is.True);

            Assert.That(ledger.TransferUnit(
                RaidTraceabilityOwnerKey.Container(corpseEntity),
                RaidTraceabilityOwnerKey.PlayerBackpack(playerBEntity),
                weaponIdx, postRecord, postRecord), Is.True);
            Assert.That(ledger.TransferStackable(
                RaidTraceabilityOwnerKey.Container(corpseEntity),
                RaidTraceabilityOwnerKey.PlayerBackpack(playerBEntity),
                gemIdx, 1, isGem: true), Is.True);

            // Player B extracts with weapon (dungeon by PlayerA + town gem by PlayerA) & loose gem (dungeon by PlayerA)
            var rawItems = new List<StashItem>
            {
                new(weaponDef.LootId, 1, -1, new EquipmentInstance(null, postMods)),
                new(new LootId(GemId), 1)
            };
            Assert.That(ledger.ResolveExtractionPayload(
                playerBEntity, PlayerB, _catalog, rawItems, default,
                out List<StashItem> enrichedItems, out _), Is.True);

            Assert.That(enrichedItems.Count, Is.EqualTo(2));
            LootTraceability expectedDungeonByA = LootTraceability.CreateDungeon(RaidId, PlayerA.Value);
            Assert.That(enrichedItems[0].Instance.Traceability, Is.EqualTo(expectedDungeonByA));
            Assert.That(enrichedItems[0].Instance.Modifiers.Value.TryGetGemSocket(0, out WeaponGemSocket sock0), Is.True);
            Assert.That(sock0.TryGetTraceability(out LootTraceability actualSocketTrace), Is.True);
            Assert.That(actualSocketTrace, Is.EqualTo(townGemTrace), "Socketed gem must retain original Town traceability.");

            Assert.That(enrichedItems[1].HasUnitTraceability, Is.True);
            Assert.That(enrichedItems[1].UnitTraceability, Is.EqualTo(expectedDungeonByA));

            // Wire DTO & JSON check against ItemInstances.js contract
            InventoryItemData[] dtos = RemoteInventoryService.MapResultItems(enrichedItems, RaidId);
            var request = new PublishExtractionResultRequest
            {
                raidId = RaidId,
                resultId = $"{RaidId}:{PlayerB.Value}:1",
                resultSequence = 1,
                targetCharacterId = PlayerB.Value,
                items = dtos,
                preparedEquipment = PreparedEquipmentData.FromLoadout(default),
                experienceGranted = 0,
                issuedAt = "2026-01-01T00:00:00.000Z"
            };
            JObject wire = JObject.Parse(InventoryRequestJson.Encode(request));
            var wireItems = (JArray)wire["items"];
            Assert.That((string)wireItems[0]["traceability"]["origin"], Is.EqualTo("dungeon"));
            Assert.That((string)wireItems[0]["traceability"]["acquiredByPlayerId"], Is.EqualTo(PlayerA.Value));
            Assert.That((string)wireItems[0]["gemTraceabilities"][0]["origin"], Is.EqualTo("town"));
            Assert.That((string)wireItems[0]["gemTraceabilities"][0]["acquiredByPlayerId"], Is.EqualTo(PlayerA.Value));
            Assert.That((string)wireItems[1]["traceability"]["origin"], Is.EqualTo("dungeon"));
            Assert.That((string)wireItems[1]["traceability"]["acquiredByPlayerId"], Is.EqualTo(PlayerA.Value));
            Assert.That(wireItems[1]["lots"], Is.Null, "Loose gems must never carry stackable lots on extraction wire.");
        }

        [Test]
        public void HostMigrationReset_FailsClosedToTownOnSubsequentExtraction()
        {
            CatalogOrFallback(out _, out _, out int boneIdx, out _, out _);
            var ledger = new RaidLootTraceabilityLedger(RaidId);
            RaidParticipantId.TryCreate(1, out RaidParticipantId partA);
            var playerAEntity = new EntityId(101);
            var chestEntity = new EntityId(201);

            ledger.RegisterPlayerEntity(playerAEntity, PlayerA, partA);
            ledger.RecordDungeonStackableSpawn(RaidTraceabilityOwnerKey.Container(chestEntity), boneIdx, 3);
            Assert.That(ledger.TransferStackable(
                RaidTraceabilityOwnerKey.Container(chestEntity),
                RaidTraceabilityOwnerKey.PlayerBackpack(playerAEntity),
                boneIdx, 3), Is.True);

            ledger.ResetForHostMigration();

            Assert.That(ledger.ResolveExtractionPayload(
                playerAEntity, PlayerA, _catalog, new[] { new StashItem(new LootId(ResourceId), 3) }, default,
                out List<StashItem> items, out _), Is.True);
            Assert.That(items[0].TraceabilityLots.Count, Is.EqualTo(1));
            Assert.That(items[0].TraceabilityLots[0].Traceability.Origin, Is.EqualTo("town"));
            Assert.That(items[0].TraceabilityLots[0].Traceability.AcquisitionRunId, Is.EqualTo(string.Empty));
        }
    }
}
#endif
