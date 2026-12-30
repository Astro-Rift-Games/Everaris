using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.GoblinRaider
{
    public struct GoblinLootBagSlot : INetworkStruct
    {
        public int CatalogIndex;
        public int Quantity;
        public RaidLootPickupCompactOriginState OriginState;
        public EquipmentUnitNetworkData Record;
        public TickTimer UtilityCooldown;

        public bool IsEmpty => Quantity <= 0;
    }

    /// <summary>
    /// Internal 3-slot loot bag carried by a Goblin Raider (GD-28 §§5, 8, 9, US-106).
    /// Preserves exact origins, equipment unit records, utility cooldowns, and FIFO traceability.
    /// Never equips or consumes stored items; transfers them intact into reserved corpse slots on death.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class GoblinLootBagController : NetworkBehaviour, IEnemyCorpseBonusLootProvider
    {
        public const int SlotCapacity = GoblinRaiderProfileRules.InternalBagCapacity;

        [SerializeField] private LootDefinitionCatalog _lootCatalog;

        [Networked, Capacity(SlotCapacity)]
        private NetworkArray<GoblinLootBagSlot> Slots => default;

        [Networked] public int BagChangeSequence { get; private set; }

        public LootDefinitionCatalog LootCatalog => _lootCatalog;

        public bool HasBonusCorpseLoot
        {
            get
            {
                if (Object == null || !Object.IsValid) return false;
                for (int i = 0; i < SlotCapacity; i++)
                {
                    if (!Slots[i].IsEmpty) return true;
                }
                return false;
            }
        }

        public int OccupiedSlotCount
        {
            get
            {
                if (Object == null || !Object.IsValid) return 0;
                int count = 0;
                for (int i = 0; i < SlotCapacity; i++)
                {
                    if (!Slots[i].IsEmpty) count++;
                }
                return count;
            }
        }

        public bool TryGetSlot(int index, out GoblinLootBagSlot slot)
        {
            slot = default;
            if (Object == null || !Object.IsValid || index < 0 || index >= SlotCapacity) return false;
            slot = Slots[index];
            return true;
        }

        public bool CanAcceptAny(LootDefinition definition, int amount) =>
            ComputeAdmissibleAmount(definition, amount) > 0;

        public int ComputeAdmissibleAmount(LootDefinition definition, int amount)
        {
            if (Object == null || !Object.IsValid || _lootCatalog == null || definition == null || amount <= 0)
            {
                return 0;
            }

            if (!_lootCatalog.TryGetIndex(definition.LootId, out int catalogIndex))
            {
                return 0;
            }

            Span<GoblinLootBagRules.SlotView> views = stackalloc GoblinLootBagRules.SlotView[SlotCapacity];
            for (int i = 0; i < SlotCapacity; i++)
            {
                GoblinLootBagSlot s = Slots[i];
                if (s.IsEmpty)
                {
                    views[i] = new GoblinLootBagRules.SlotView(-1, 0, false);
                }
                else
                {
                    bool isEq = _lootCatalog.TryGetByIndex(s.CatalogIndex, out LootDefinition existingDef) &&
                                EquipmentInstance.IsEquipment(existingDef);
                    views[i] = new GoblinLootBagRules.SlotView(s.CatalogIndex, s.Quantity, isEq);
                }
            }

            return GoblinLootBagRules.ComputeAdmissibleAmount(
                views,
                catalogIndex,
                definition.StackMax,
                EquipmentInstance.IsEquipment(definition),
                amount);
        }

        /// <summary>
        /// Revalidates availability and capacity, then atomically collects up to the admissible quantity
        /// from <paramref name="pickup"/> into this Goblin's 3-slot bag.
        /// </summary>
        public int TryCollectFromPickupAuthoritative(NetworkLootPickup pickup, EntityId goblinId)
        {
            if (!HasStateAuthority || Object == null || !Object.IsValid || Runner == null ||
                pickup == null || pickup.Object == null || !pickup.Object.IsValid ||
                !pickup.IsAvailable || pickup.LootDefinition == null || _lootCatalog == null)
            {
                return 0;
            }

            LootDefinition def = pickup.LootDefinition;
            int admissible = ComputeAdmissibleAmount(def, pickup.Amount);
            if (admissible <= 0)
            {
                return 0;
            }

            if (!pickup.TryCollectByGoblin(
                    goblinId,
                    admissible,
                    out LootDefinition collectedDef,
                    out int collectedAmount,
                    out RaidLootOriginTransfer collectedOrigins,
                    out EquipmentUnitNetworkData collectedModifiers,
                    out TickTimer collectedCooldown) ||
                collectedDef == null || collectedAmount <= 0 || collectedOrigins == null)
            {
                return 0;
            }

            if (!_lootCatalog.TryGetIndex(collectedDef.LootId, out int catalogIndex))
            {
                Debug.LogError($"{nameof(GoblinLootBagController)}: missing catalog index for '{collectedDef.Id}'.", this);
                return 0;
            }

            bool isEquipment = EquipmentInstance.IsEquipment(collectedDef);
            StoreIntoSlots(catalogIndex, collectedDef.StackMax, isEquipment, collectedAmount, collectedOrigins, collectedModifiers, collectedCooldown);
            BagChangeSequence++;
            return collectedAmount;
        }

        private void StoreIntoSlots(
            int catalogIndex,
            int stackMax,
            bool isEquipment,
            int amount,
            RaidLootOriginTransfer incomingOrigins,
            EquipmentUnitNetworkData incomingModifiers,
            TickTimer incomingCooldown)
        {
            if (isEquipment)
            {
                for (int i = 0; i < SlotCapacity; i++)
                {
                    if (!Slots[i].IsEmpty) continue;
                    RaidLootPickupOriginStateCodec.TryEncode(incomingOrigins, 1, out RaidLootPickupCompactOriginState encoded);
                    Slots.Set(i, new GoblinLootBagSlot
                    {
                        CatalogIndex = catalogIndex,
                        Quantity = 1,
                        OriginState = encoded,
                        Record = incomingModifiers,
                        UtilityCooldown = incomingCooldown
                    });
                    return;
                }
                return;
            }

            int remaining = amount;
            RaidLootOriginTransfer pendingOrigins = incomingOrigins;
            int effectiveStackMax = Math.Max(1, stackMax);

            // Pass 1: merge into existing partial stacks of the same catalog index.
            for (int i = 0; i < SlotCapacity && remaining > 0; i++)
            {
                GoblinLootBagSlot existing = Slots[i];
                if (existing.IsEmpty || existing.CatalogIndex != catalogIndex || existing.Quantity >= effectiveStackMax)
                {
                    continue;
                }

                int space = effectiveStackMax - existing.Quantity;
                int add = Math.Min(remaining, space);
                if (!pendingOrigins.TrySplit(add, out RaidLootOriginTransfer addedOrigins, out RaidLootOriginTransfer leftoverOrigins))
                {
                    break;
                }

                RaidLootPickupOriginStateCodec.TryDecode(existing.OriginState, existing.Quantity, out RaidLootOriginTransfer currentOrigins);
                RaidLootOriginTransfer merged = MergeOrigins(currentOrigins, addedOrigins);
                int nextQty = existing.Quantity + add;
                if (!RaidLootPickupOriginStateCodec.TryEncode(merged, nextQty, out RaidLootPickupCompactOriginState encoded))
                {
                    break;
                }

                TickTimer mergedCooldown = MergeCooldown(existing.UtilityCooldown, incomingCooldown);
                existing.Quantity = nextQty;
                existing.OriginState = encoded;
                existing.UtilityCooldown = mergedCooldown;
                Slots.Set(i, existing);

                remaining -= add;
                pendingOrigins = leftoverOrigins;
            }

            // Pass 2: occupy empty slots.
            for (int i = 0; i < SlotCapacity && remaining > 0; i++)
            {
                if (!Slots[i].IsEmpty) continue;
                int add = Math.Min(remaining, effectiveStackMax);
                if (!pendingOrigins.TrySplit(add, out RaidLootOriginTransfer addedOrigins, out RaidLootOriginTransfer leftoverOrigins))
                {
                    break;
                }

                if (!RaidLootPickupOriginStateCodec.TryEncode(addedOrigins, add, out RaidLootPickupCompactOriginState encoded))
                {
                    break;
                }

                Slots.Set(i, new GoblinLootBagSlot
                {
                    CatalogIndex = catalogIndex,
                    Quantity = add,
                    OriginState = encoded,
                    Record = default,
                    UtilityCooldown = incomingCooldown
                });

                remaining -= add;
                pendingOrigins = leftoverOrigins;
            }
        }

        private TickTimer MergeCooldown(TickTimer a, TickTimer b)
        {
            if (Runner == null) return b;
            bool aActive = !a.ExpiredOrNotRunning(Runner);
            bool bActive = !b.ExpiredOrNotRunning(Runner);
            if (aActive && bActive) return a.TargetTick >= b.TargetTick ? a : b;
            return aActive ? a : (bActive ? b : TickTimer.None);
        }

        private static RaidLootOriginTransfer MergeOrigins(RaidLootOriginTransfer a, RaidLootOriginTransfer b)
        {
            var totals = new SortedDictionary<RaidLootOrigin, int>();
            Accumulate(a, totals);
            Accumulate(b, totals);

            var buckets = new List<RaidLootOriginBucket>(totals.Count);
            foreach (KeyValuePair<RaidLootOrigin, int> kvp in totals)
            {
                buckets.Add(new RaidLootOriginBucket(kvp.Key, kvp.Value));
            }

            return new RaidLootOriginTransfer(buckets);
        }

        private static void Accumulate(RaidLootOriginTransfer transfer, SortedDictionary<RaidLootOrigin, int> totals)
        {
            if (transfer == null) return;
            for (int i = 0; i < transfer.Count; i++)
            {
                RaidLootOriginBucket bucket = transfer.Buckets[i];
                if (!bucket.IsValid) continue;
                totals[bucket.Origin] = totals.TryGetValue(bucket.Origin, out int existing)
                    ? existing + bucket.Amount
                    : bucket.Amount;
            }
        }

        public void TransferBonusLootToCorpseAuthoritative(NetworkLootContainer corpseContainer, NetworkRunner runner)
        {
            if (!HasStateAuthority || Object == null || !Object.IsValid ||
                corpseContainer == null || _lootCatalog == null)
            {
                return;
            }

            EntityId goblinId = new EntityId(unchecked((int)Object.Id.Raw));
            bool transferredAny = false;

            for (int i = 0; i < SlotCapacity; i++)
            {
                GoblinLootBagSlot slot = Slots[i];
                if (slot.IsEmpty) continue;

                if (!_lootCatalog.TryGetByIndex(slot.CatalogIndex, out LootDefinition def) || def == null)
                {
                    continue;
                }

                if (!RaidLootPickupOriginStateCodec.TryDecode(slot.OriginState, slot.Quantity, out RaidLootOriginTransfer origins))
                {
                    continue;
                }

                if (!slot.Record.IsEmpty)
                {
                    origins = origins.WithRecord(slot.Record);
                }

                if (corpseContainer.TryDepositTransferredBagEntryAuthoritative(
                        def.LootId,
                        slot.Quantity,
                        origins,
                        slot.UtilityCooldown,
                        goblinId))
                {
                    Slots.Set(i, default);
                    transferredAny = true;
                }
            }

            if (transferredAny)
            {
                BagChangeSequence++;
            }
        }
    }
}
