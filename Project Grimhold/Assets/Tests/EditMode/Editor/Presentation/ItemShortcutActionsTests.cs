using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    public sealed class ItemShortcutActionsTests
    {
        private const EquipmentSlot AMain = EquipmentSlot.WeaponSetAMainHand;
        private const EquipmentSlot AOff = EquipmentSlot.WeaponSetAOffHand;
        private const EquipmentSlot BMain = EquipmentSlot.WeaponSetBMainHand;
        private const EquipmentSlot BOff = EquipmentSlot.WeaponSetBOffHand;

        [Test]
        public void Weapon_TakesTheFirstFreeHand_InTheSameOrderWhateverTheMenuOrder()
        {
            Assert.That(Target(new[] { AMain, AOff, BMain, BOff }, AMain), Is.EqualTo(AOff));
            Assert.That(Target(new[] { AMain, BMain, AOff, BOff }, AMain), Is.EqualTo(AOff));
        }

        [Test]
        public void EveryHandTaken_ReplacesTheFirstEnabledOne() =>
            Assert.That(Target(new[] { AMain, AOff, BMain, BOff }, AMain, AOff, BMain, BOff), Is.EqualTo(AMain));

        [Test]
        public void Shield_TriesBothOffHandsBeforeAnyMainHand()
        {
            Assert.That(Target(new[] { AMain, BMain, AOff, BOff }, true), Is.EqualTo(AOff));
            Assert.That(Target(new[] { AMain, BMain, AOff, BOff }, true, AOff), Is.EqualTo(BOff));
        }

        [Test]
        public void DisabledDestination_IsSkippedForAnEnabledOne()
        {
            var actions = new List<LootContextActionDescriptor> { Equip(AMain, false), Equip(BMain, true) };
            Assert.That(ItemShortcutActions.FindEquipOrUse(actions, _ => false), Is.EqualTo(1));
        }

        [Test]
        public void EquippableItemThatCannotBeEquippedNow_IsReportedAndNeverUsed()
        {
            var actions = new List<LootContextActionDescriptor> { Use(), Equip(EquipmentSlot.Helmet, false) };
            Assert.That(ItemShortcutActions.FindEquipOrUse(actions, _ => false), Is.EqualTo(1));
        }

        [Test]
        public void ItemWithoutDestinations_IsUsed_AndOtherActionsAreNeverPicked()
        {
            var drop = new LootContextActionDescriptor(LootDropContextActionProvider.DropAllId, "Soltar todo", true, null);
            Assert.That(ItemShortcutActions.FindEquipOrUse(new[] { drop, Use() }, _ => false), Is.EqualTo(1));
            Assert.That(ItemShortcutActions.FindEquipOrUse(new[] { drop }, _ => false), Is.EqualTo(-1));
        }

        [Test]
        public void Mark_ShowsTheShortcutOnlyOnTheActionThatCtrlRuns_AndKeepsItsLabel()
        {
            var actions = new List<LootContextActionDescriptor> { Equip(AMain, true), Equip(AOff, true) };
            ItemShortcutActions.MarkEquipOrUse(actions, slot => slot == AMain);
            Assert.That(actions.Select(action => action.Shortcut), Is.EqualTo(new[] { null, ItemGestures.EquipOrUseShortcut }));
            Assert.That(actions[1].Label, Is.EqualTo(AOff.ToString()));
            Assert.That(actions[1].EquipDestination, Is.EqualTo(AOff));
        }

        [Test]
        public void Mark_LeavesADisabledActionWithoutShortcut()
        {
            var actions = new List<LootContextActionDescriptor> { Equip(EquipmentSlot.Helmet, false) };
            ItemShortcutActions.MarkEquipOrUse(actions, _ => false);
            Assert.That(actions[0].Shortcut, Is.Null);
        }

        private static EquipmentSlot Target(EquipmentSlot[] menu, params EquipmentSlot[] occupied) => Target(menu, false, occupied);

        private static EquipmentSlot Target(EquipmentSlot[] menu, bool prefersOffHand, params EquipmentSlot[] occupied)
        {
            LootContextActionDescriptor[] actions = menu.Select(slot => Equip(slot, true)).ToArray();
            return actions[ItemShortcutActions.FindEquipOrUse(actions, slot => occupied.Contains(slot), prefersOffHand)].EquipDestination;
        }

        private static LootContextActionDescriptor Equip(EquipmentSlot slot, bool enabled) =>
            new(new LootContextActionId("equip." + slot), slot.ToString(), enabled, null, slot);

        private static LootContextActionDescriptor Use() =>
            new(LootConsumeContextActionProvider.ConsumeId, "Usar", true, null);
    }
}
