using System;
using UnityEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Grimhold.Backend
{
    /// <summary>Town entries carry slots; extraction wire payloads deliberately remain aggregate.</summary>
    public static class InventoryRequestJson
    {
        [Serializable]
        private struct AggregateItem
        {
            public string lootId;
            public int amount;
        }

        [Serializable]
        private sealed class Extraction
        {
            public string raidId;
            public int resultSequence;
            public AggregateItem[] items;
        }

        [Serializable]
        private sealed class UnifiedExtraction
        {
            public string raidId;
            public int resultSequence;
            public AggregateItem[] items;
            public PreparedEquipmentData preparedEquipment;
            public ExtractionProgressionData progression;
        }

        public static string Encode<T>(T body)
        {
            if (body is UpgradeItemRequest upgrade)
                return new JObject
                {
                    ["transactionId"] = upgrade.transactionId, ["expectedRevision"] = upgrade.expectedRevision,
                    ["merchant"] = upgrade.merchant, ["operation"] = upgrade.operation, ["instanceId"] = upgrade.instanceId,
                    ["location"] = upgrade.location,
                    ["slot"] = upgrade.location == UpgradeItemRequest.EquipmentLocation
                        ? PreparedEquipmentJsonConverter.Name(upgrade.equipmentSlot) : (JToken)upgrade.loadoutSlot
                }.ToString(Formatting.None);
            if (body is InstallGemRequest install)
            {
                var json = new JObject
                {
                    ["transactionId"] = install.transactionId, ["weaponList"] = ListName(install.weaponList),
                    ["weaponSlot"] = install.weaponSlot, ["instanceId"] = install.instanceId,
                    ["gemList"] = ListName(install.gemList), ["gemSlot"] = install.gemSlot,
                    ["gemLootId"] = install.gemLootId
                };
                // Schema 4 names the exact gem unit; a schema 3 request has none and keeps its previous shape.
                if (!string.IsNullOrEmpty(install.gemInstanceId)) json["gemInstanceId"] = install.gemInstanceId;
                json["expectedRevision"] = install.expectedRevision;
                return json.ToString(Formatting.None);
            }
            if (body is FuseGemsRequest fuse)
            {
                var gems = new JArray();
                foreach (var gem in fuse.gems ?? Array.Empty<FuseGemsRequest.Gem>())
                    gems.Add(new JObject
                    {
                        ["list"] = ListName(gem.list), ["slot"] = gem.slot, ["lootId"] = gem.lootId, ["instanceId"] = gem.instanceId
                    });
                return new JObject
                {
                    ["transactionId"] = fuse.transactionId, ["expectedRevision"] = fuse.expectedRevision, ["gems"] = gems
                }.ToString(Formatting.None);
            }
            if (body is GemPieceOperationRequest pieceOperation)
            {
                var json = new JObject
                {
                    ["transactionId"] = pieceOperation.transactionId, ["expectedRevision"] = pieceOperation.expectedRevision
                };
                AddPieceAddress(json, pieceOperation.equipped, pieceOperation.equipmentSlot, pieceOperation.pieceList, pieceOperation.pieceSlot);
                json["instanceId"] = pieceOperation.instanceId;
                return json.ToString(Formatting.None);
            }
            if (body is ImbueGemRequest imbueGem)
            {
                var json = new JObject
                {
                    ["transactionId"] = imbueGem.transactionId, ["expectedRevision"] = imbueGem.expectedRevision
                };
                AddPieceAddress(json, imbueGem.equipped, imbueGem.equipmentSlot, imbueGem.pieceList, imbueGem.pieceSlot);
                json["instanceId"] = imbueGem.instanceId;
                json["gem"] = new JObject
                {
                    ["list"] = ListName(imbueGem.gem.list), ["slot"] = imbueGem.gem.slot,
                    ["lootId"] = imbueGem.gem.lootId, ["instanceId"] = imbueGem.gem.instanceId
                };
                return json.ToString(Formatting.None);
            }
            if (body is UpdatePreparedEquipmentRequest equipment && equipment.instanceEquipment.HasValue)
            {
                var json = new JObject();
                foreach (var slot in EquipmentSlotRules.AllSlots)
                {
                    var data = equipment.instanceEquipment.Value;
                    string id = data.Get(slot);
                    JToken entry = JValue.CreateNull();
                    if (!string.IsNullOrEmpty(id))
                    {
                        EquipmentInstanceData instance = null;
                        data.instances?.TryGetValue(slot, out instance);
                        if (instance == null || !EquipmentInstance.IsValidId(instance.instanceId))
                            throw new ArgumentException("Prepared equipment requires a backend instance ID.");
                        entry = new JObject { ["lootId"] = id, ["instanceId"] = instance.instanceId };
                    }
                    json[PreparedEquipmentJsonConverter.Name(slot)] = entry;
                }
                json["expectedRevision"] = equipment.expectedRevision;
                return json.ToString(Formatting.None);
            }
            if (body is CommitExtractionRequest legacy)
                return JsonUtility.ToJson(new Extraction
                { raidId = legacy.raidId, resultSequence = legacy.resultSequence, items = Aggregate(legacy.items) });
            if (body is CommitExtractionUnifiedRequest unified)
                return JsonUtility.ToJson(new UnifiedExtraction
                {
                    raidId = unified.raidId, resultSequence = unified.resultSequence, items = Aggregate(unified.items),
                    preparedEquipment = unified.preparedEquipment, progression = unified.progression
                });
            if (body is PublishExtractionResultRequest published)
                return new JObject
                {
                    ["raidId"] = published.raidId, ["resultId"] = published.resultId,
                    ["resultSequence"] = published.resultSequence, ["targetCharacterId"] = published.targetCharacterId,
                    ["items"] = ResultItems(published.items),
                    ["preparedEquipment"] = ResultEquipment(published.preparedEquipment),
                    ["experienceGranted"] = published.experienceGranted, ["issuedAt"] = published.issuedAt,
                    ["hostSignature"] = published.hostSignature
                }.ToString(Formatting.None);
            if (body is ShopTradeRequest trade)
            {
                var obj = new JObject
                {
                    ["transactionId"] = trade.transactionId,
                    ["expectedRevision"] = trade.expectedRevision
                };
                if (trade.purchases != null)
                {
                    var pArr = new JArray();
                    foreach (var p in trade.purchases)
                        pArr.Add(new JObject { ["lootId"] = p.lootId, ["amount"] = p.amount });
                    obj["purchases"] = pArr;
                }
                if (trade.sales != null)
                {
                    var sArr = new JArray();
                    foreach (var s in trade.sales)
                        sArr.Add(new JObject { ["lootId"] = s.lootId, ["amount"] = s.amount, ["sourceSlot"] = s.sourceSlot });
                    obj["sales"] = sArr;
                }
                if (trade.buybacks != null && trade.buybacks.Length > 0)
                {
                    var bArr = new JArray();
                    foreach (var b in trade.buybacks)
                        bArr.Add(new JObject { ["entryId"] = b.entryId, ["amount"] = b.amount });
                    obj["buybacks"] = bArr;
                }
                if (!string.IsNullOrEmpty(trade.weekId)) obj["weekId"] = trade.weekId;
                if (!string.IsNullOrEmpty(trade.merchantId)) obj["merchantId"] = trade.merchantId;
                return obj.ToString(Formatting.None);
            }
            return JsonUtility.ToJson(body);
        }

        /// <summary>
        /// An equipped piece is addressed by its equipment slot name and carries no pieceSlot (the backend ignores it); a stored
        /// piece by its list and slot. Shared by every gem operation that acts on one piece.
        /// </summary>
        private static void AddPieceAddress(JObject json, bool equipped, EquipmentSlot equipmentSlot, InventoryList pieceList, int pieceSlot)
        {
            if (equipped)
            {
                json["pieceList"] = "equipment";
                json["equipmentSlot"] = PreparedEquipmentJsonConverter.Name(equipmentSlot);
            }
            else
            {
                json["pieceList"] = ListName(pieceList);
                json["pieceSlot"] = pieceSlot;
            }
        }

        private static string ListName(InventoryList list) => list switch
        {
            InventoryList.Stash => "stash", InventoryList.Loadout => "loadout",
            _ => throw new ArgumentOutOfRangeException(nameof(list))
        };

        /// <summary>Quantity-only bodies: units of one template merge into a single amount.</summary>
        private static AggregateItem[] Aggregate(InventoryItemData[] items)
        {
            if (items == null) return null;
            var result = new System.Collections.Generic.List<AggregateItem>(items.Length);
            foreach (InventoryItemData item in items)
            {
                int index = result.FindIndex(existing => existing.lootId == item.lootId);
                if (index < 0) result.Add(new AggregateItem { lootId = item.lootId, amount = item.amount });
                else result[index] = new AggregateItem { lootId = item.lootId, amount = result[index].amount + item.amount };
            }
            return result.ToArray();
        }

        /// <summary>ID-free result items: one entry per equipment/gem unit, modifiers only when present, provenance (v7) or lots/traceability (v8).</summary>
        private static JArray ResultItems(InventoryItemData[] items)
        {
            var array = new JArray();
            if (items == null) return array;
            foreach (InventoryItemData item in items)
            {
                var entry = new JObject { ["lootId"] = item.lootId, ["amount"] = item.amount };
                if (item.instance?.modifiers != null) entry["modifiers"] = ModifiersJson(item.instance.modifiers);
                if (item.instance?.traceability != null) entry["traceability"] = TraceabilityJson(item.instance.traceability);
                if (item.gemTraceabilities != null)
                {
                    var gemTraces = new JArray();
                    foreach (LootTraceabilityData gt in item.gemTraceabilities)
                        gemTraces.Add(gt != null ? TraceabilityJson(gt) : JValue.CreateNull());
                    entry["gemTraceabilities"] = gemTraces;
                }
                if (item.instance == null && item.lots != null && item.lots.Length > 0)
                {
                    var lots = new JArray();
                    foreach (LootTraceabilityLotData lot in item.lots) lots.Add(LotJson(lot));
                    entry["lots"] = lots;
                }
                // Schema 7 stackables name their provenance; a unit acquired in the raid carries no expedition (the server stamps it).
                else if (item.instance == null && !string.IsNullOrEmpty(item.origin))
                {
                    entry["origin"] = item.origin;
                    if (!string.IsNullOrEmpty(item.expeditionId)) entry["expeditionId"] = item.expeditionId;
                }
                array.Add(entry);
            }
            return array;
        }

        /// <summary>ID-free prepared equipment: each slot is null or {lootId, modifiers?, traceability?, gemTraceabilities?}.</summary>
        private static JObject ResultEquipment(PreparedEquipmentData data)
        {
            var json = new JObject();
            foreach (var slot in EquipmentSlotRules.AllSlots)
            {
                string id = data.Get(slot);
                JToken entry = JValue.CreateNull();
                if (!string.IsNullOrEmpty(id))
                {
                    var unit = new JObject { ["lootId"] = id };
                    EquipmentInstanceData instance = null;
                    data.instances?.TryGetValue(slot, out instance);
                    if (instance?.modifiers != null)
                    {
                        unit["modifiers"] = ModifiersJson(instance.modifiers);
                        if (instance.modifiers.gems != null && HasSocketTraceability(instance.modifiers.gems))
                        {
                            var gemTraces = new JArray();
                            foreach (WeaponGemData gem in instance.modifiers.gems)
                                gemTraces.Add(gem?.traceability != null ? TraceabilityJson(gem.traceability) : JValue.CreateNull());
                            unit["gemTraceabilities"] = gemTraces;
                        }
                    }
                    if (instance?.traceability != null) unit["traceability"] = TraceabilityJson(instance.traceability);
                    entry = unit;
                }
                json[PreparedEquipmentJsonConverter.Name(slot)] = entry;
            }
            return json;
        }

        private static bool HasSocketTraceability(WeaponGemData[] gems)
        {
            for (int i = 0; i < gems.Length; i++)
                if (gems[i]?.traceability != null) return true;
            return false;
        }

        private static JObject TraceabilityJson(LootTraceabilityData trace) => new()
        {
            ["origin"] = trace.origin ?? ItemProvenance.WireTown,
            ["acquisitionRunId"] = trace.acquisitionRunId ?? string.Empty,
            ["acquiredByPlayerId"] = trace.acquiredByPlayerId ?? string.Empty,
            ["hasBeenExtracted"] = trace.hasBeenExtracted,
            ["firstExtractionRunId"] = trace.firstExtractionRunId ?? string.Empty,
            ["firstExtractedByPlayerId"] = trace.firstExtractedByPlayerId ?? string.Empty
        };

        private static JObject LotJson(LootTraceabilityLotData lot) => new()
        {
            ["amount"] = lot.amount,
            ["origin"] = lot.origin ?? ItemProvenance.WireTown,
            ["acquisitionRunId"] = lot.acquisitionRunId ?? string.Empty,
            ["acquiredByPlayerId"] = lot.acquiredByPlayerId ?? string.Empty,
            ["hasBeenExtracted"] = lot.hasBeenExtracted,
            ["firstExtractionRunId"] = lot.firstExtractionRunId ?? string.Empty,
            ["firstExtractedByPlayerId"] = lot.firstExtractedByPlayerId ?? string.Empty
        };

        private static JObject ModifiersJson(WeaponInstanceModifiersData modifiers)
        {
            var json = new JObject();
            // A shield without sockets that holds an imbuing is exactly { imbue }: no socket fields, no level (TASK-348).
            if (modifiers.IsShieldImbueShape)
            {
                AddImbue(json, modifiers);
                return json;
            }
            // Armor pieces carry their level (ItemInstanceArchitecture §4.4) and, with sockets, the socket fields after it.
            if (modifiers.IsArmorShape) json["upgradeLevel"] = modifiers.upgradeLevel.Value;
            else
            {
                if (modifiers.primary != null) json["primary"] = ScalingJson(modifiers.primary);
                if (modifiers.secondary != null) json["secondary"] = ScalingJson(modifiers.secondary);
            }
            if (modifiers.IsArmorShape && modifiers.gemSocketCount == 0)
            {
                AddImbue(json, modifiers);
                return json;
            }
            json["gemSocketCount"] = modifiers.gemSocketCount;
            var gems = new JArray();
            // The Raid result boundary stays id-free (TASK-343 L3): sockets carry the gem LootId only.
            foreach (WeaponGemData gem in modifiers.gems ?? Array.Empty<WeaponGemData>())
                gems.Add(string.IsNullOrEmpty(gem?.lootId) ? JValue.CreateNull() : (JToken)gem.lootId);
            json["gems"] = gems;
            AddImbue(json, modifiers);
            return json;
        }

        /// <summary>The optional elemental imbuing (inventory schema 6), always the last key; an absent imbuing writes nothing.</summary>
        private static void AddImbue(JObject json, WeaponInstanceModifiersData modifiers)
        {
            if (modifiers.imbue == null) return;
            json["imbue"] = new JObject { ["element"] = modifiers.imbue.element };
        }

        private static JObject ScalingJson(WeaponScalingModifierData scaling) =>
            new JObject { ["attribute"] = scaling.attribute, ["grade"] = scaling.grade };
    }
}
