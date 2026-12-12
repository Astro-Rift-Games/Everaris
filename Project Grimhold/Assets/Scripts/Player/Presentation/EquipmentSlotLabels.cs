/// <summary>
/// The one Spanish name of each equipment slot, shared by everything that shows or builds text around a slot: the Raid and Town
/// "Equipar en ..." context actions, the cell tooltips of the shared Inventory panel and the Stash. Weapon slots keep the names the
/// Game Design documents use ("Set A / Mano principal").
/// </summary>
public static class EquipmentSlotLabels
{
    /// <summary>The player-facing name of <paramref name="slot"/>; "Equipamiento" for a value that is not a slot.</summary>
    public static string For(EquipmentSlot slot) => slot switch
    {
        EquipmentSlot.WeaponSetAMainHand => "Set A / Mano principal",
        EquipmentSlot.WeaponSetAOffHand => "Set A / Mano secundaria",
        EquipmentSlot.WeaponSetBMainHand => "Set B / Mano principal",
        EquipmentSlot.WeaponSetBOffHand => "Set B / Mano secundaria",
        EquipmentSlot.Helmet => "Casco",
        EquipmentSlot.Armor => "Armadura",
        EquipmentSlot.Gloves => "Guantes",
        EquipmentSlot.Boots => "Botas",
        EquipmentSlot.Necklace => "Collar",
        _ => "Equipamiento"
    };

    /// <summary>The context action label that equips an item into <paramref name="slot"/>.</summary>
    public static string EquipAction(EquipmentSlot slot) => $"Equipar en {For(slot)}";
}
