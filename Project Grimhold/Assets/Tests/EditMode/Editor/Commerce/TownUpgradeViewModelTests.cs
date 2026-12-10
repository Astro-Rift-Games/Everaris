#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;

/// <summary>TASK-303 T5 (S2, S3, S6, S8): what the Mejoras tab shows for each target and preview (Doc 23 §11).</summary>
public sealed class TownUpgradeViewModelTests
{
    private LootDefinitionCatalog _catalog;

    [OneTimeSetUp]
    public void LoadCatalog() => _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
        "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

    private LootDefinition Def(string id)
    {
        Assert.That(_catalog.TryGet(id, out var definition), Is.True, id);
        return definition;
    }

    private static Dictionary<string, int> Counts(params (string id, int amount)[] entries) =>
        entries.ToDictionary(e => e.id, e => e.amount);

    private NpcUpgradePreview Preview(string id, NpcUpgradeOperation operation, WeaponInstanceModifiers? weapon, int level, int gold,
        Dictionary<string, int> inventory, Dictionary<string, int> stash) =>
        NpcUpgradeRules.Preview(TownMerchantType.Blacksmith, operation, new NpcUpgradeSubject(Def(id), weapon, level), gold, inventory, stash);

    private static WeaponInstanceModifiers Weapon(WeaponScalingGrade grade, int sockets = 0)
    {
        WeaponScalingModifier primary = default;
        if (grade != WeaponScalingGrade.None) WeaponScalingModifier.TryCreate(CharacterAttribute.Dexterity, grade, out primary, out _);
        Assert.That(WeaponInstanceModifiers.TryCreate(primary, default, CharacterAttribute.Dexterity, sockets, default, default,
            out var modifiers, out string error), Is.True, error);
        return modifiers;
    }

    [Test]
    public void ArmorPreview_ShowsLevelDefenseValueGoldAndMaterialsAgainstInventory()
    {
        var definition = Def("heavy_armor_breastplate");
        var preview = Preview("heavy_armor_breastplate", NpcUpgradeOperation.ArmorLevel, null, 2, 500,
            Counts(("RES_BLACK_IRON", 4), ("RES_ANCIENT_ARMOR", 1)), Counts(("RES_ANCIENT_ARMOR", 3)));
        int physical = definition.ArmorDefinition.PhysicalDefense;
        int magical = definition.ArmorDefinition.MagicalDefense;

        var lines = TownUpgradeViewModel.PreviewLines(preview, _catalog);

        Assert.That(lines, Is.EqualTo(new[]
        {
            "Nivel: +2 -> +3",
            $"Defensa física: {physical * 110 / 100} -> {physical * 115 / 100}",
            $"Defensa mágica: {magical * 110 / 100} -> {magical * 115 / 100}",
            $"Valor de objeto: {definition.ObjectValue + 35} -> {definition.ObjectValue + 60}",
            "Oro: 140 (tienes 500)",
            $"{Def("RES_BLACK_IRON").DisplayName}: 4/4 en Inventario",
            $"{Def("RES_ANCIENT_ARMOR").DisplayName}: 1/2 en Inventario (3 en Stash, no se usan)",
            "Faltan materiales en el Inventario; los del Stash no se usan para mejorar."
        }));
    }

    [Test]
    public void WeaponScalingPreview_ShowsGradeTransition()
    {
        var preview = Preview("rapier", NpcUpgradeOperation.PrimaryScaling, null, 0, 60, Counts(("RES_RUNE_FRAGMENT", 2)), Counts());
        var lines = TownUpgradeViewModel.PreviewLines(preview, _catalog);
        Assert.That(lines[0], Is.EqualTo("Escalado principal: sin escalado -> E"));
        Assert.That(lines, Does.Contain("Oro: 60 (tienes 60)"));
        Assert.That(lines.Last(), Is.EqualTo($"{Def("RES_RUNE_FRAGMENT").DisplayName}: 2/2 en Inventario"));
    }

    [Test]
    public void SocketPreview_ShowsSocketTransition()
    {
        var preview = Preview("rapier", NpcUpgradeOperation.UnlockSocket, Weapon(WeaponScalingGrade.E), 0, 999, Counts(), Counts());
        Assert.That(TownUpgradeViewModel.PreviewLines(preview, _catalog)[0], Is.EqualTo("Ranuras: 0 -> 1"));
        Assert.That(TownUpgradeViewModel.PreviewLines(preview, _catalog)[1], Is.EqualTo($"Se desbloquea la ranura 1 por {preview.GoldRequired} Oro"), "names the slot and its price");
    }

    [Test]
    public void LimitPreview_ShowsCurrentStateAndReasonWithoutCosts()
    {
        var preview = Preview("rapier", NpcUpgradeOperation.PrimaryScaling, Weapon(WeaponScalingGrade.C), 0, 999, Counts(), Counts());
        Assert.That(TownUpgradeViewModel.PreviewLines(preview, _catalog), Is.EqualTo(new[]
        {
            "Escalado principal: C",
            NpcUpgradeMessages.NpcLimit
        }));
    }

    [Test]
    public void Operation_DisabledAtLimitWithReason_EnabledWhenConfirmable()
    {
        var limit = Preview("heavy_armor_breastplate", NpcUpgradeOperation.ArmorLevel, null, 3, 999, Counts(), Counts());
        var blocked = TownUpgradeViewModel.Operation(limit);
        Assert.That(blocked.Label, Is.EqualTo("Reforzar armadura"));
        Assert.That(blocked.Enabled, Is.False);
        Assert.That(blocked.Reason, Is.EqualTo("Límite de mejora del NPC alcanzado (+3)"));

        var ready = TownUpgradeViewModel.Operation(Preview("rapier", NpcUpgradeOperation.UnlockSocket, null, 0, 999, Counts(), Counts()));
        Assert.That(ready.Label, Is.EqualTo("Desbloquear ranura"));
        Assert.That(ready.Enabled, Is.True);
        Assert.That(ready.Reason, Is.Empty);
        Assert.That(TownUpgradeViewModel.Operation(Preview("rapier", NpcUpgradeOperation.PrimaryScaling, null, 0, 0, Counts(), Counts())).Label,
            Is.EqualTo("Mejorar escalado"));
    }

    [Test]
    public void RowTitle_TagsEquippedAndCurrentState()
    {
        Assert.That(TownUpgradeViewModel.RowTitle(Def("heavy_armor_breastplate"), new EquipmentInstance(null, null, 2), true),
            Is.EqualTo($"{Def("heavy_armor_breastplate").DisplayName} +2 (Equipado)"));
        Assert.That(TownUpgradeViewModel.RowTitle(Def("rapier"), new EquipmentInstance(null, Weapon(WeaponScalingGrade.D, 1)), false),
            Is.EqualTo($"{Def("rapier").DisplayName} [D, 1 ranura]"));
        Assert.That(TownUpgradeViewModel.RowTitle(Def("rapier"), new EquipmentInstance(null), false),
            Is.EqualTo(Def("rapier").DisplayName));
    }

    [Test]
    public void Changes_Armor_FlagsEveryValueThatChanges()
    {
        var definition = Def("heavy_armor_breastplate");
        var preview = Preview("heavy_armor_breastplate", NpcUpgradeOperation.ArmorLevel, null, 2, 500, Counts(("RES_BLACK_IRON", 4), ("RES_ANCIENT_ARMOR", 2)), Counts());
        int physical = definition.ArmorDefinition.PhysicalDefense;
        int magical = definition.ArmorDefinition.MagicalDefense;

        var changes = TownUpgradeViewModel.Changes(preview);

        Assert.That(changes.Select(c => c.Label), Is.EqualTo(new[] { "Nivel", "Defensa física", "Defensa mágica", "Valor de objeto" }));
        Assert.That(changes[0].Current, Is.EqualTo("+2"));
        Assert.That(changes[0].Projected, Is.EqualTo("+3"));
        Assert.That(changes[0].Changed, Is.True);
        Assert.That(changes[1].Current, Is.EqualTo((physical * 110 / 100).ToString()));
        Assert.That(changes[1].Projected, Is.EqualTo((physical * 115 / 100).ToString()));
        Assert.That(changes[1].Changed, Is.EqualTo(physical * 110 / 100 != physical * 115 / 100));
        Assert.That(changes[2].Changed, Is.EqualTo(magical * 110 / 100 != magical * 115 / 100));
        Assert.That(changes[3].Current, Is.EqualTo((definition.ObjectValue + 35).ToString()));
        Assert.That(changes[3].Projected, Is.EqualTo((definition.ObjectValue + 60).ToString()));
        Assert.That(changes[3].Changed, Is.True);
    }

    [Test]
    public void Changes_Socket_ShowsSocketAndValueTransition()
    {
        var preview = Preview("rapier", NpcUpgradeOperation.UnlockSocket, Weapon(WeaponScalingGrade.E), 0, 999, Counts(), Counts());
        var changes = TownUpgradeViewModel.Changes(preview);
        Assert.That(changes[0].Label, Is.EqualTo("Ranuras"));
        Assert.That(changes[0].Current, Is.EqualTo("0"));
        Assert.That(changes[0].Projected, Is.EqualTo("1"));
        Assert.That(changes[0].Changed, Is.True);
        Assert.That(changes.Select(c => c.Label), Does.Contain("Valor de objeto"));
    }

    [Test]
    public void Changes_AtLimit_ShowsOnlyTheCurrentStateAndFlagsNothing()
    {
        var preview = Preview("rapier", NpcUpgradeOperation.PrimaryScaling, Weapon(WeaponScalingGrade.C), 0, 999, Counts(), Counts());
        var changes = TownUpgradeViewModel.Changes(preview);
        Assert.That(changes.Count, Is.EqualTo(1));
        Assert.That(changes[0].Label, Is.EqualTo("Escalado principal"));
        Assert.That(changes[0].Current, Is.EqualTo("C"));
        Assert.That(changes[0].HasProjection, Is.False);
        Assert.That(changes[0].Changed, Is.False);
    }

    [Test]
    public void Costs_MarkAffordabilityPerResource_AndKeepTheStashNote()
    {
        var preview = Preview("heavy_armor_breastplate", NpcUpgradeOperation.ArmorLevel, null, 2, 100,
            Counts(("RES_BLACK_IRON", 4), ("RES_ANCIENT_ARMOR", 1)), Counts(("RES_ANCIENT_ARMOR", 3)));

        var costs = TownUpgradeViewModel.Costs(preview, _catalog);

        Assert.That(costs.Count, Is.EqualTo(3));
        Assert.That(costs[0].Label, Is.EqualTo("Oro"));
        Assert.That(costs[0].Required, Is.EqualTo(140));
        Assert.That(costs[0].Owned, Is.EqualTo(100));
        Assert.That(costs[0].Affordable, Is.False, "100 gold owned against 140");
        Assert.That(costs[0].Note, Is.Empty);
        Assert.That(costs[1].Label, Is.EqualTo(Def("RES_BLACK_IRON").DisplayName));
        Assert.That(costs[1].Required, Is.EqualTo(4));
        Assert.That(costs[1].Owned, Is.EqualTo(4));
        Assert.That(costs[1].Affordable, Is.True);
        Assert.That(costs[1].Note, Is.Empty);
        Assert.That(costs[2].Label, Is.EqualTo(Def("RES_ANCIENT_ARMOR").DisplayName));
        Assert.That(costs[2].Required, Is.EqualTo(2));
        Assert.That(costs[2].Owned, Is.EqualTo(1));
        Assert.That(costs[2].Affordable, Is.False);
        Assert.That(costs[2].Note, Is.EqualTo("3 en Stash, no se usan"));
    }

    [Test]
    public void Costs_AtLimit_AreEmpty()
    {
        var preview = Preview("rapier", NpcUpgradeOperation.PrimaryScaling, Weapon(WeaponScalingGrade.C), 0, 999, Counts(), Counts());
        Assert.That(TownUpgradeViewModel.Costs(preview, _catalog), Is.Empty);
    }

    [Test]
    public void ConfirmLabel_NamesTheOperationAndItsCost()
    {
        var socket = Preview("rapier", NpcUpgradeOperation.UnlockSocket, Weapon(WeaponScalingGrade.E), 0, 999, Counts(), Counts());
        Assert.That(socket.GoldRequired, Is.GreaterThan(0));
        Assert.That(TownUpgradeViewModel.ConfirmLabel(socket), Is.EqualTo($"Desbloquear ranura {socket.ProjectedSocketCount} · {socket.GoldRequired} Oro"));

        var armor = Preview("heavy_armor_breastplate", NpcUpgradeOperation.ArmorLevel, null, 2, 500, Counts(), Counts());
        Assert.That(TownUpgradeViewModel.ConfirmLabel(armor), Is.EqualTo("Reforzar armadura · 140 Oro + materiales"));

        var limit = Preview("heavy_armor_breastplate", NpcUpgradeOperation.ArmorLevel, null, 3, 999, Counts(), Counts());
        Assert.That(TownUpgradeViewModel.ConfirmLabel(limit), Is.EqualTo("Reforzar armadura"));
    }

    [Test]
    public void Operation_BlockedOnesCarryAStatusLabel_ReadyOnesDoNot()
    {
        var blocked = TownUpgradeViewModel.Operation(Preview("heavy_armor_breastplate", NpcUpgradeOperation.ArmorLevel, null, 3, 999, Counts(), Counts()));
        Assert.That(blocked.StatusLabel, Is.EqualTo("Bloqueada"));
        var ready = TownUpgradeViewModel.Operation(Preview("rapier", NpcUpgradeOperation.UnlockSocket, null, 0, 999, Counts(), Counts()));
        Assert.That(ready.StatusLabel, Is.Empty);
    }

    [Test]
    public void RowTooltipBody_ListsSecondaryLineEquippedAndAvailabilityOnePerLine()
    {
        Assert.That(TownUpgradeViewModel.RowTooltipBody("Nivel +2", true, "Disponible"), Is.EqualTo("Nivel +2\nEquipado\nDisponible"));
        Assert.That(TownUpgradeViewModel.RowTooltipBody("Sin mejoras", false, "Bloqueado"), Is.EqualTo("Sin mejoras\nBloqueado"));
    }

    [Test]
    public void Row_NameSubtitleAndAvailabilityCopy()
    {
        Assert.That(TownUpgradeViewModel.RowName(Def("rapier")), Is.EqualTo(Def("rapier").DisplayName));
        Assert.That(TownUpgradeViewModel.RowName(null), Is.Empty);
        Assert.That(TownUpgradeViewModel.RowSubtitle(new EquipmentInstance(null, null, 2)), Is.EqualTo("Nivel +2"));
        Assert.That(TownUpgradeViewModel.RowSubtitle(new EquipmentInstance(null, Weapon(WeaponScalingGrade.D, 1))), Is.EqualTo("Grado D · 1 ranura"));
        Assert.That(TownUpgradeViewModel.RowSubtitle(new EquipmentInstance(null)), Is.EqualTo("Sin mejoras"));
        Assert.That(TownUpgradeViewModel.AvailabilityLabel(true), Is.EqualTo("Disponible"));
        Assert.That(TownUpgradeViewModel.AvailabilityLabel(false), Is.EqualTo("Bloqueado"));
    }

    [Test]
    public void AvailabilityLabel_OfABlockedRow_ListsEachDistinctReasonOnItsOwnLine()
    {
        string limit = "Límite de mejora del NPC alcanzado (+3)";
        string sockets = "Las demás ranuras se desbloquean en el Altar de la Dungeon.";

        Assert.That(TownUpgradeViewModel.AvailabilityLabel(false, new[] { limit, sockets, limit }), Is.EqualTo("Bloqueado\n" + limit + "\n" + sockets));
        Assert.That(TownUpgradeViewModel.AvailabilityLabel(false, new string[0]), Is.EqualTo("Bloqueado"));
        Assert.That(TownUpgradeViewModel.AvailabilityLabel(true, new[] { limit }), Is.EqualTo("Disponible"), "An available row has nothing to explain.");
    }
}
#endif
