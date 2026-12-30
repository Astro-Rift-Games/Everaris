using System;
using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.GoblinRaider
{
    /// <summary>
    /// Pure rules for the Goblin Raider's 3-slot internal loot bag (GD-28 §§5, 9, CA-16, CA-17).
    /// Supports partial stack transfers up to StackMax; equipment occupies 1 slot per piece.
    /// </summary>
    public static class GoblinLootBagRules
    {
        public readonly struct SlotView
        {
            public readonly int CatalogIndex;
            public readonly int Quantity;
            public readonly bool IsEquipment;

            public bool IsEmpty => Quantity <= 0 || CatalogIndex < 0;

            public SlotView(int catalogIndex, int quantity, bool isEquipment)
            {
                CatalogIndex = catalogIndex;
                Quantity = quantity;
                IsEquipment = isEquipment;
            }
        }

        /// <summary>
        /// Computes how many units of an incoming item fit inside the bag (capped at <paramref name="requestedAmount"/>).
        /// </summary>
        public static int ComputeAdmissibleAmount(
            ReadOnlySpan<SlotView> slots,
            int catalogIndex,
            int stackMax,
            bool isEquipment,
            int requestedAmount)
        {
            if (catalogIndex < 0 || requestedAmount <= 0 || slots.Length == 0)
            {
                return 0;
            }

            if (isEquipment)
            {
                for (int i = 0; i < slots.Length; i++)
                {
                    if (slots[i].IsEmpty)
                    {
                        return 1;
                    }
                }

                return 0;
            }

            int effectiveStackMax = Math.Max(1, stackMax);
            int capacity = 0;
            for (int i = 0; i < slots.Length; i++)
            {
                SlotView s = slots[i];
                if (!s.IsEmpty && !s.IsEquipment && s.CatalogIndex == catalogIndex)
                {
                    capacity += Math.Max(0, effectiveStackMax - s.Quantity);
                }
                else if (s.IsEmpty)
                {
                    capacity += effectiveStackMax;
                }
            }

            return Math.Min(requestedAmount, capacity);
        }
    }
}
