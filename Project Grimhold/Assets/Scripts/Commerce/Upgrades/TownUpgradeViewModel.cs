using System.Collections.Generic;

/// <summary>
/// Pure presentation copy for the Mejoras tab: row titles, operation buttons and preview lines built from
/// NpcUpgradePreview. Holds no state and never mutates the instance (Doc 23 §11).
/// </summary>
public static class TownUpgradeViewModel
{
    public static string OperationLabel(NpcUpgradeOperation operation) => operation switch
    {
        NpcUpgradeOperation.PrimaryScaling => "Mejorar escalado",
        NpcUpgradeOperation.UnlockSocket => "Desbloquear ranura",
        _ => "Reforzar armadura"
    };

    public static TownUpgradeOperationViewModel Operation(NpcUpgradePreview preview) =>
        new(preview.Operation, OperationLabel(preview.Operation), preview.CanConfirm, NpcUpgradeMessages.For(preview));


    public const string GoldLabel = "Oro";

    /// <summary>Item name alone, for the prominent line of a list row and the detail header.</summary>
    public static string RowName(LootDefinition definition) => definition != null ? definition.DisplayName : string.Empty;

    /// <summary>Secondary row line: armor level, weapon grade and sockets, e.g. "Nivel +2 · 1 ranura"; "Sin mejoras" when plain.</summary>
    public static string RowSubtitle(EquipmentInstance instance)
    {
        var parts = new List<string>(3);
        if (instance != null)
        {
            if (instance.ArmorUpgradeLevel > 0) parts.Add($"Nivel +{instance.ArmorUpgradeLevel}");
            if (instance.Modifiers is { } weapon && weapon.HasPrimary && weapon.Primary.Grade != WeaponScalingGrade.None)
                parts.Add($"Grado {weapon.Primary.Grade}");
            int sockets = instance.GemSocketCount;
            if (sockets > 0) parts.Add(sockets == 1 ? "1 ranura" : $"{sockets} ranuras");
        }
        return parts.Count > 0 ? string.Join(" · ", parts) : "Sin mejoras";
    }

    /// <summary>Hover text under the item name: secondary line, "Equipado" when worn, then availability, one per line.</summary>
    public static string RowTooltipBody(string subtitle, bool isEquipped, string availabilityLabel)
    {
        var lines = new List<string>(3);
        if (!string.IsNullOrEmpty(subtitle)) lines.Add(subtitle);
        if (isEquipped) lines.Add("Equipado");
        if (!string.IsNullOrEmpty(availabilityLabel)) lines.Add(availabilityLabel);
        return string.Join("\n", lines);
    }

    public static string AvailabilityLabel(bool available) => available ? "Disponible" : "Bloqueado";

    /// <summary>"Bloqueado" and, one per line, why: the distinct block reasons of the row's operations. Without a reason it is the plain label.</summary>
    public static string AvailabilityLabel(bool available, IReadOnlyList<string> blockReasons)
    {
        if (available || blockReasons == null || blockReasons.Count == 0) return AvailabilityLabel(available);
        var distinct = new List<string>(blockReasons.Count);
        foreach (string reason in blockReasons)
            if (!string.IsNullOrEmpty(reason) && !distinct.Contains(reason)) distinct.Add(reason);
        return distinct.Count == 0 ? AvailabilityLabel(available) : AvailabilityLabel(available) + "\n" + string.Join("\n", distinct);
    }

    /// <summary>
    /// Before/after rows of the selected operation. <see cref="UpgradeChangeLine.Changed"/> marks values that differ;
    /// a blocked limit has no next step, so it shows the current state only and flags nothing.
    /// </summary>
    public static IReadOnlyList<UpgradeChangeLine> Changes(NpcUpgradePreview preview)
    {
        var lines = new List<UpgradeChangeLine>(4);
        if (preview == null) return lines;
        bool hasStep = HasStep(preview);
        switch (preview.Operation)
        {
            case NpcUpgradeOperation.PrimaryScaling:
                lines.Add(Change("Escalado principal", Grade(preview.CurrentGrade), Grade(preview.ProjectedGrade), hasStep));
                break;
            case NpcUpgradeOperation.UnlockSocket:
                lines.Add(Change("Ranuras", preview.CurrentSocketCount.ToString(), preview.ProjectedSocketCount.ToString(), hasStep));
                break;
            default:
                lines.Add(Change("Nivel", $"+{preview.CurrentArmorLevel}", $"+{preview.ProjectedArmorLevel}", hasStep));
                lines.Add(Change("Defensa física", preview.CurrentPhysicalDefense.ToString(), preview.ProjectedPhysicalDefense.ToString(), hasStep));
                lines.Add(Change("Defensa mágica", preview.CurrentMagicalDefense.ToString(), preview.ProjectedMagicalDefense.ToString(), hasStep));
                break;
        }
        if (hasStep) lines.Add(Change("Valor de objeto", preview.CurrentObjectValue.ToString(), preview.ProjectedObjectValue.ToString(), true));
        return lines;
    }

    /// <summary>Gold, then each material, against what the player owns; Inventory only, the Stash is just a hint.</summary>
    public static IReadOnlyList<UpgradeCostLine> Costs(NpcUpgradePreview preview, LootDefinitionCatalog catalog)
    {
        var lines = new List<UpgradeCostLine>(4);
        if (preview == null || !HasStep(preview)) return lines;
        lines.Add(new UpgradeCostLine(GoldLabel, preview.GoldRequired, preview.GoldAvailable,
            preview.GoldAvailable >= preview.GoldRequired, string.Empty));
        foreach (var material in preview.Materials)
        {
            string name = catalog != null && catalog.TryGet(material.LootId, out var definition) ? definition.DisplayName : material.LootId;
            string note = !material.IsSatisfied && material.InStash > 0 ? $"{material.InStash} en Stash, no se usan" : string.Empty;
            lines.Add(new UpgradeCostLine(name, material.Required, material.InInventory, material.IsSatisfied, note));
        }
        return lines;
    }

    /// <summary>Confirm button copy: the operation and its cost, e.g. "Desbloquear ranura · 100 Oro".</summary>
    public static string ConfirmLabel(NpcUpgradePreview preview)
    {
        if (preview == null) return MerchantUpgradeDetailViewModel.DefaultConfirmLabel;
        string label = OperationLabel(preview.Operation);
        if (!HasStep(preview)) return label;
        if (preview.Operation == NpcUpgradeOperation.UnlockSocket) label += $" {preview.ProjectedSocketCount}";
        label += $" · {preview.GoldRequired} {GoldLabel}";
        return preview.Materials.Count > 0 ? label + " + materiales" : label;
    }

    /// <summary>Display name plus current state, e.g. "Peto +2 (Equipado)" or "Estoque [D, 1 ranura]".</summary>
    public static string RowTitle(LootDefinition definition, EquipmentInstance instance, bool isEquipped)
    {
        string title = definition != null ? definition.DisplayName : string.Empty;
        if (instance != null && instance.ArmorUpgradeLevel > 0) title += $" +{instance.ArmorUpgradeLevel}";
        if (instance != null)
        {
            var parts = new List<string>(2);
            if (instance.Modifiers is { } weapon && weapon.HasPrimary && weapon.Primary.Grade != WeaponScalingGrade.None)
                parts.Add(weapon.Primary.Grade.ToString());
            int sockets = instance.GemSocketCount;
            if (sockets > 0) parts.Add(sockets == 1 ? "1 ranura" : $"{sockets} ranuras");
            if (parts.Count > 0) title += $" [{string.Join(", ", parts)}]";
        }
        return isEquipped ? title + " (Equipado)" : title;
    }

    /// <summary>Current -> projected state, then gold and Inventory materials, then the block reason if any.</summary>
    public static IReadOnlyList<string> PreviewLines(NpcUpgradePreview preview, LootDefinitionCatalog catalog)
    {
        var lines = new List<string>(8);
        if (preview == null) return lines;
        bool hasStep = HasStep(preview);
        switch (preview.Operation)
        {
            case NpcUpgradeOperation.PrimaryScaling:
                lines.Add(hasStep ? $"Escalado principal: {Grade(preview.CurrentGrade)} -> {Grade(preview.ProjectedGrade)}"
                    : $"Escalado principal: {Grade(preview.CurrentGrade)}");
                break;
            case NpcUpgradeOperation.UnlockSocket:
                lines.Add(hasStep ? $"Ranuras: {preview.CurrentSocketCount} -> {preview.ProjectedSocketCount}"
                    : $"Ranuras: {preview.CurrentSocketCount}");
                if (hasStep) lines.Add($"Se desbloquea la ranura {preview.ProjectedSocketCount} por {preview.GoldRequired} Oro");
                break;
            default:
                lines.Add(Transition("Nivel", $"+{preview.CurrentArmorLevel}", $"+{preview.ProjectedArmorLevel}", hasStep));
                lines.Add(Transition("Defensa física", preview.CurrentPhysicalDefense.ToString(), preview.ProjectedPhysicalDefense.ToString(), hasStep));
                lines.Add(Transition("Defensa mágica", preview.CurrentMagicalDefense.ToString(), preview.ProjectedMagicalDefense.ToString(), hasStep));
                break;
        }
        if (hasStep)
        {
            lines.Add($"Valor de objeto: {preview.CurrentObjectValue} -> {preview.ProjectedObjectValue}");
            lines.Add($"Oro: {preview.GoldRequired} (tienes {preview.GoldAvailable})");
            foreach (var material in preview.Materials) lines.Add(MaterialLine(material, catalog));
        }
        string reason = NpcUpgradeMessages.For(preview);
        if (!string.IsNullOrEmpty(reason)) lines.Add(reason);
        return lines;
    }

    private static string MaterialLine(in NpcUpgradeMaterialLine line, LootDefinitionCatalog catalog)
    {
        string name = catalog != null && catalog.TryGet(line.LootId, out var definition) ? definition.DisplayName : line.LootId;
        string text = $"{name}: {line.InInventory}/{line.Required} en Inventario";
        return !line.IsSatisfied && line.InStash > 0 ? text + $" ({line.InStash} en Stash, no se usan)" : text;
    }

    // A priced step (gold, with or without materials) means there is a next state to show; a blocked limit has neither.
    private static bool HasStep(NpcUpgradePreview preview) => preview.GoldRequired > 0 || preview.Materials.Count > 0;

    private static UpgradeChangeLine Change(string label, string current, string projected, bool hasStep) =>
        new(label, current, hasStep ? projected : string.Empty, hasStep && current != projected);

    private static string Transition(string label, string current, string projected, bool hasStep) =>
        hasStep ? $"{label}: {current} -> {projected}" : $"{label}: {current}";

    private static string Grade(WeaponScalingGrade grade) => grade == WeaponScalingGrade.None ? "sin escalado" : grade.ToString();
}
