using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

/// <summary>
/// Builds definition and weapon instance equipment information for inventory presentation. Every presentation carries the same
/// content twice: the flat <see cref="EquipmentTooltipPresentation.Body"/> for hosts that show one text block, and the structured
/// <see cref="EquipmentTooltipPresentation.Details"/> for hierarchical views. Both come from one <see cref="Sheet"/>, so they
/// cannot drift apart.
/// </summary>
public static class EquipmentTooltipPresentationBuilder
{
    private const string InvalidConfigurationMessage =
        "Estadísticas no disponibles por configuración inválida";
    private const string NoStatisticsMessage = "Sin estadísticas de equipamiento";
    private const string RequirementLabel = "Requisito";
    private const string NoRequirements = "Ninguno";
    private const string GemCategoryLabel = "Categoría";
    private const string PhysicalDefenseLabel = "Defensa Física";
    private const string MagicalDefenseLabel = "Defensa Mágica";
    private const string GemEffectLabel = "Efecto";
    private const string GemSecondaryEffectLabel = "Efecto secundario";
    private const string ElementalNoteLabel = "No se engarza";
    private const string ElementalNoteValue = "el Herrero la usa para imbuir equipamiento.";
    private static readonly CultureInfo SpanishCulture = CultureInfo.GetCultureInfo("es-ES");

    public static EquipmentTooltipPresentation Build(LootDefinition definition)
    {
        if (definition == null)
        {
            return Unresolved();
        }

        return Present(definition, Compose(definition));
    }

    /// <summary>
    /// Builds a weapon instance tooltip with its own scaling, installed gems and the effective damage
    /// for the supplied attributes. Installed gems resolve their name from <paramref name="catalog"/>, which may be null only when
    /// no gem is installed, and, when <paramref name="gemEffects"/> is supplied, list the effect of each conventional gem. An
    /// elemental imbuing (TASK-348) adds one "Imbución" line. Non-weapon definitions use the definition-only presentation.
    /// </summary>
    public static EquipmentTooltipPresentation Build(
        LootDefinition definition,
        in WeaponInstanceModifiers instance,
        in CharacterAttributeState attributes,
        LootDefinitionCatalog catalog,
        GemEffectTable gemEffects = null)
    {
        if (definition == null || definition.Category != LootCategory.Weapon)
        {
            return Build(definition);
        }

        string title = ResolveTitle(definition);
        WeaponDefinition weapon = definition.WeaponDefinition;
        if (weapon == null || !weapon.TryValidate(out _) ||
            !WeaponScalingContributionsResolver.TryResolve(
                instance,
                weapon.NaturalScalingAttribute,
                out WeaponScalingContributions contributions) ||
            !WeaponGemLootLookup.TryValidateInstalledGems(instance, catalog) ||
            !WeaponDamageCalculator.TryCalculate(
                weapon.BaseDamage,
                attributes,
                contributions,
                out float effectiveDamage))
        {
            return Present(definition, Composed.Invalid(title));
        }

        Sheet sheet = BuildWeaponBaseStatistics(weapon);
        sheet.Property("Escalado", FormatScaling(instance));
        AddGemSockets(sheet, ReadGemSockets(instance), GemSocketRules.MaxSockets(GemSocketPieceKind.Weapon), catalog, gemEffects);
        AddImbue(sheet, instance.Imbue, isWeapon: true);
        sheet.Property("Daño efectivo", FormatNumber(effectiveDamage));
        return Present(definition, Composed.Functional(title, sheet));
    }

    /// <summary>Town entry projection. An instance needs confirmed attributes, never a zero-value substitute.</summary>
    public static EquipmentTooltipPresentation Build(
        LootDefinition definition,
        EquipmentInstance instance,
        CharacterAttributeState? attributes,
        LootDefinitionCatalog catalog,
        GemEffectTable gemEffects = null)
    {
        // A loose gem has no equipment instance: its tooltip is still the gem one, with the configured effects when supplied.
        if (definition == null || instance == null) return Build(definition, default(GemInstance), gemEffects);
        if (definition.Category != LootCategory.Weapon) return BuildPieceWithSockets(definition, instance, catalog, gemEffects);
        if (!instance.Modifiers.HasValue || !attributes.HasValue)
            return Present(definition, Composed.Invalid(ResolveTitle(definition)));
        return Build(definition, instance.Modifiers.Value, attributes.Value, catalog, gemEffects);
    }

    /// <summary>
    /// Tooltip of one loose gem (Doc 25 sections 2, 3 and 8): its family and size, effect category, primary effect (when
    /// <paramref name="gemEffects"/> is supplied) and, on a Perfecta whose <paramref name="gem"/> identity carries one, its secondary
    /// effect. An elemental gem says it is not socketed. Any other definition gets its definition-only presentation.
    /// </summary>
    public static EquipmentTooltipPresentation Build(LootDefinition definition, GemInstance gem, GemEffectTable gemEffects)
    {
        if (definition == null)
        {
            return Unresolved();
        }

        return Present(definition, Compose(definition, gem, gemEffects));
    }

    private static EquipmentTooltipPresentation Unresolved() =>
        new(EquipmentTooltipPresentationStatus.UnresolvedDefinition, string.Empty, string.Empty);

    private static Composed Compose(LootDefinition definition, GemInstance gem = default, GemEffectTable gemEffects = null)
    {
        string title = ResolveTitle(definition);

        if (IsGem(definition))
        {
            return ComposeGem(title, definition.GemDefinition, gem, gemEffects);
        }

        if (definition.Category == LootCategory.Weapon)
        {
            return ComposeWeapon(title, definition.WeaponDefinition);
        }

        if (definition.Category == LootCategory.Shield)
        {
            return ComposeShield(title, definition.ShieldDefinition);
        }

        if (IsArmorCategory(definition.Category))
        {
            return ComposeArmor(title, definition.ArmorDefinition);
        }

        if (definition.Category == LootCategory.Necklace)
        {
            return ComposeNecklace(title, definition.NecklaceDefinition);
        }

        return Composed.NoStatistics(title);
    }

    /// <summary>
    /// A shield or armor piece shows its definition statistics and, once it has sockets (TASK-344), the same socket line as a
    /// weapon, then its elemental imbuing (TASK-348) when it has one. A piece with neither keeps the definition-only presentation.
    /// </summary>
    private static EquipmentTooltipPresentation BuildPieceWithSockets(
        LootDefinition definition,
        EquipmentInstance instance,
        LootDefinitionCatalog catalog,
        GemEffectTable gemEffects)
    {
        Composed statistics = Compose(definition);
        int socketCount = instance.GemSocketCount;
        bool imbued = instance.HasImbue;
        if (statistics.Status != EquipmentTooltipPresentationStatus.FunctionalStatistics || (socketCount <= 0 && !imbued))
        {
            return Present(definition, statistics);
        }

        GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind pieceKind);
        if (socketCount > 0)
        {
            var sockets = new WeaponGemSocket[socketCount];
            for (int index = 0; index < socketCount; index++)
            {
                instance.TryGetGemSocket(index, out sockets[index]);
                if (sockets[index].IsOccupied && !WeaponGemLootLookup.TryGetGemLoot(sockets[index].GemLootId, catalog, out _))
                {
                    return Present(definition, Composed.Invalid(statistics.Title));
                }
            }

            AddGemSockets(statistics.Sheet, sockets, GemSocketRules.MaxSockets(pieceKind), catalog, gemEffects);
        }

        AddImbue(statistics.Sheet, instance.Imbue, isWeapon: false);
        return Present(definition, statistics);
    }

    private static bool IsGem(LootDefinition definition) =>
        definition.GemDefinition != null && definition.GemDefinition.TryValidate(out _);

    /// <summary>
    /// A loose gem: effect category and primary effect for a socketable one, the secondary effect of a Perfecta that carries one, or
    /// for an elemental gem the note that it is not socketed but consumed by the Blacksmith (Doc 25 section 10). Without a table the
    /// effect line is simply absent: the effect values are configuration and are never replaced by the baseline here.
    /// </summary>
    private static Composed ComposeGem(string title, GemDefinition definition, GemInstance gem, GemEffectTable gemEffects)
    {
        var sheet = new Sheet();
        if (definition.Family == GemFamily.Elemental)
        {
            sheet.Property(ElementalNoteLabel, ElementalNoteValue);
            return Composed.Functional(title, sheet);
        }

        if (GemSocketCompatibilityRules.TryGetEffectCategory(definition.Type, out GemEffectCategory category))
        {
            sheet.Property(GemCategoryLabel, GemInstallPreview.LabelFor(category));
        }

        if (GemEffectText.TryDescribeWithCap(definition, gemEffects, out string effect))
        {
            sheet.Property(GemEffectLabel, effect);
        }

        if (gem.IsPresent && gem.HasSecondaryEffect && gem.TryValidateFor(definition, out _))
        {
            sheet.Property(GemSecondaryEffectLabel, GemEffectText.TypeName(gem.SecondaryEffect));
        }

        return Composed.Functional(title, sheet);
    }

    private static Composed ComposeWeapon(string title, WeaponDefinition weapon)
    {
        if (weapon == null || !weapon.TryValidate(out _))
        {
            return Composed.Invalid(title);
        }

        Sheet sheet = BuildWeaponBaseStatistics(weapon);
        sheet.Property("Escalado", FormatScaling(weapon.OffensiveScaling));
        return Composed.Functional(title, sheet);
    }

    private static Sheet BuildWeaponBaseStatistics(WeaponDefinition weapon)
    {
        var sheet = new Sheet();
        sheet.Property("Daño base", $"{FormatNumber(weapon.BaseDamage)} ({FormatDamageType(weapon.DamageType)})");
        sheet.Property("Intervalo", $"{FormatNumber(weapon.AttackIntervalSeconds)} s");
        sheet.Property("Alcance", FormatNumber(weapon.Range));
        sheet.Property("Costo de Stamina", FormatNumber(weapon.StaminaCost));
        sheet.Property("Manos", weapon.Handedness == WeaponHandedness.TwoHanded ? "2" : "1");
        sheet.Requirement(FormatRequirements(weapon.AttributeRequirements));
        return sheet;
    }

    private static Composed ComposeArmor(string title, ArmorDefinition armor)
    {
        if (armor == null || !armor.TryValidate(out _))
        {
            return Composed.Invalid(title);
        }

        MaximumResourceModifier modifier = armor.MaximumResourceModifier;
        var sheet = new Sheet();
        sheet.Property(PhysicalDefenseLabel, armor.PhysicalDefense.ToString());
        sheet.Property(MagicalDefenseLabel, armor.MagicalDefense.ToString());
        sheet.Property("Bono", FormatResourceBonus(modifier));
        return Composed.Functional(title, sheet);
    }

    /// <summary>
    /// A necklace shows its one passive bonus (Doc 09 §18.1) on a single "Bono" line, in the words armor uses: the resource bonuses
    /// read as armor's ("+15 Vida máxima") and the defense bonuses carry the names of its defense lines ("+10 Defensa Física").
    /// It has no defenses of its own, scaling or requirements, so nothing else is listed.
    /// </summary>
    private static Composed ComposeNecklace(string title, NecklaceDefinition necklace)
    {
        if (necklace == null || !necklace.TryValidate(out _))
        {
            return Composed.Invalid(title);
        }

        var sheet = new Sheet();
        sheet.Property("Bono", FormatNecklaceBonus(necklace.BonusType, necklace.Amount));
        return Composed.Functional(title, sheet);
    }

    private static string FormatNecklaceBonus(NecklaceBonusType bonus, int amount) => bonus switch
    {
        NecklaceBonusType.MaximumHealth => FormatResourceBonus(new MaximumResourceModifier(MaximumResourceType.Health, amount)),
        NecklaceBonusType.MaximumStamina => FormatResourceBonus(new MaximumResourceModifier(MaximumResourceType.Stamina, amount)),
        NecklaceBonusType.MaximumMana => FormatResourceBonus(new MaximumResourceModifier(MaximumResourceType.Mana, amount)),
        NecklaceBonusType.PhysicalDefense => $"+{amount} {PhysicalDefenseLabel}",
        NecklaceBonusType.MagicalDefense => $"+{amount} {MagicalDefenseLabel}",
        _ => $"+{amount}"
    };

    private static Composed ComposeShield(string title, ShieldDefinition shield)
    {
        if (shield == null || !shield.TryValidate(out _))
        {
            return Composed.Invalid(title);
        }

        var sheet = new Sheet();
        sheet.Property("Reducción al defender", $"{FormatNumber(shield.DamageReduction * 100f)}%");
        sheet.Property("Cono frontal", $"{FormatNumber(shield.DefensiveConeDegrees)}°");
        return Composed.Functional(title, sheet);
    }

    /// <summary>Flat text and structured fields of one resolved definition, both read from the same composed statistics.</summary>
    private static EquipmentTooltipPresentation Present(LootDefinition definition, Composed composed)
    {
        string body;
        IReadOnlyList<EquipmentTooltipProperty> properties;
        string requirements = string.Empty;
        switch (composed.Status)
        {
            case EquipmentTooltipPresentationStatus.FunctionalStatistics:
                body = composed.Sheet.ToFlatText();
                properties = composed.Sheet.ToProperties();
                requirements = composed.Sheet.RequirementsOrEmpty();
                break;
            case EquipmentTooltipPresentationStatus.InvalidEquipmentConfiguration:
                body = InvalidConfigurationMessage;
                properties = new[] { new EquipmentTooltipProperty(string.Empty, InvalidConfigurationMessage) };
                break;
            default:
                // The type line already says what the item is, so the structure carries no "no statistics" note.
                body = NoStatisticsMessage;
                properties = Array.Empty<EquipmentTooltipProperty>();
                break;
        }

        var details = new EquipmentTooltipDetails(
            FormatType(definition),
            properties,
            requirements,
            CollapseWhitespace(definition.Description),
            definition.ObjectValue > 0 ? definition.ObjectValue.ToString(CultureInfo.InvariantCulture) : string.Empty);
        return new EquipmentTooltipPresentation(composed.Status, composed.Title, body, details);
    }

    /// <summary>"Gema convencional · Esquirla", "Gema elemental" or "Gema especial": elemental and special gems exist in one size only.</summary>
    private static string FormatGemType(GemDefinition gem) => gem.Family switch
    {
        GemFamily.Elemental => "Gema elemental",
        GemFamily.Special => "Gema especial",
        _ => $"Gema convencional · {FormatGemSize(gem.Size)}"
    };

    private static string FormatGemSize(GemSize size) => size switch
    {
        GemSize.Fragment => "Fragmento",
        GemSize.Shard => "Esquirla",
        GemSize.Perfect => "Perfecta",
        _ => "Gema"
    };

    private static string FormatType(LootDefinition definition) => IsGem(definition) ? FormatGemType(definition.GemDefinition) : definition.Category switch
    {
        LootCategory.Weapon => definition.WeaponDefinition != null &&
            definition.WeaponDefinition.Handedness == WeaponHandedness.TwoHanded ? "Arma · 2 manos" : "Arma · 1 mano",
        LootCategory.Shield => "Escudo",
        LootCategory.Helmet => "Casco",
        LootCategory.Armor => "Armadura",
        LootCategory.Gloves => "Guantes",
        LootCategory.Boots => "Botas",
        LootCategory.Necklace => "Collar",
        LootCategory.Resource => "Recurso",
        LootCategory.Treasure => "Tesoro",
        LootCategory.Consumable => "Consumible",
        LootCategory.Utility => "Utilidad",
        _ => "Objeto"
    };

    private static string CollapseWhitespace(string text) =>
        string.IsNullOrWhiteSpace(text) ? string.Empty : string.Join(" ", text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries));

    private static string ResolveTitle(LootDefinition definition) =>
        string.IsNullOrWhiteSpace(definition.DisplayName) ? definition.name : definition.DisplayName;

    private static string FormatRequirements(in WeaponAttributeRequirements requirements)
    {
        var text = new StringBuilder(32);
        AppendRequirement(text, "FUE", requirements.MinimumStrength);
        AppendRequirement(text, "DES", requirements.MinimumDexterity);
        AppendRequirement(text, "INT", requirements.MinimumIntelligence);
        return text.Length == 0 ? NoRequirements : text.ToString();
    }

    private static void AppendRequirement(StringBuilder text, string label, int value)
    {
        if (value <= 0)
        {
            return;
        }

        if (text.Length > 0)
        {
            text.Append(" · ");
        }

        text.Append(label);
        text.Append(' ');
        text.Append(value);
    }

    private static string FormatScaling(in WeaponOffensiveScaling scaling)
    {
        if (!scaling.HasScaling)
        {
            return "Sin escalado";
        }

        string attribute = FormatAttribute(scaling.Attribute);
        if (TryGetExactGrade(scaling.Coefficient, out WeaponScalingGrade grade))
        {
            return $"{attribute} {grade}";
        }

        return $"{attribute} ×{FormatNumber(scaling.Coefficient)}";
    }

    private static string FormatScaling(in WeaponInstanceModifiers instance)
    {
        if (!instance.HasPrimary)
        {
            return "Sin escalado";
        }

        string primary = FormatModifier(instance.Primary);
        return instance.HasSecondary ? $"{primary} · {FormatModifier(instance.Secondary)}" : primary;
    }

    private static string FormatModifier(in WeaponScalingModifier modifier) =>
        $"{FormatAttribute(modifier.Attribute)} {modifier.Grade}";

    private static WeaponGemSocket[] ReadGemSockets(in WeaponInstanceModifiers instance)
    {
        var sockets = new WeaponGemSocket[instance.GemSocketCount];
        for (int index = 0; index < sockets.Length; index++)
        {
            instance.TryGetGemSocket(index, out sockets[index]);
        }

        return sockets;
    }

    /// <summary>
    /// The socket property (each socket in order: the installed gem's name, or "vacía" when empty) followed, when
    /// <paramref name="gemEffects"/> is supplied, by one property per installed conventional gem with its effect (Doc 25
    /// section 8). Without a table only the socket property is added.
    /// </summary>
    private static void AddGemSockets(Sheet sheet, WeaponGemSocket[] sockets, int maximum, LootDefinitionCatalog catalog, GemEffectTable gemEffects)
    {
        int socketCount = sockets.Length;
        if (socketCount == 0)
        {
            sheet.Property("Ranuras", $"0/{maximum}");
            return;
        }

        var names = new StringBuilder(48);
        bool anyOccupied = false;
        for (int index = 0; index < socketCount; index++)
        {
            if (index > 0)
            {
                names.Append(", ");
            }

            if (sockets[index].IsOccupied &&
                WeaponGemLootLookup.TryGetGemLoot(sockets[index].GemLootId, catalog, out LootDefinition gem))
            {
                anyOccupied = true;
                names.Append(ResolveTitle(gem));
            }
            else
            {
                names.Append("vacía");
            }
        }

        if (!anyOccupied)
        {
            sheet.Property("Ranuras", $"{socketCount}/{maximum} ({FormatFree(socketCount)})");
            return;
        }

        sheet.Property("Ranuras", $"{socketCount}/{maximum} ({FormatFree(FreeSockets(sockets))}: {names})");
        AddGemEffects(sheet, sockets, catalog, gemEffects);
    }

    /// <summary>
    /// The "Imbución" property of an imbued piece, such as "Fuego (el elemento se aplica a todo el daño del golpe, sin daño adicional)" on a weapon or
    /// "Hielo (+15% de resistencia a Hielo)" on a shield or an armor piece. A piece without an imbuing adds nothing.
    /// </summary>
    private static int FreeSockets(WeaponGemSocket[] sockets)
    {
        int free = 0;
        foreach (WeaponGemSocket socket in sockets) if (!socket.IsOccupied) free++;
        return free;
    }

    private static string FormatFree(int free) => free == 1 ? "1 libre" : $"{free} libres";

    private static void AddImbue(Sheet sheet, EquipmentImbue imbue, bool isWeapon)
    {
        string line = ImbueText.Line(imbue, isWeapon);
        if (line.Length > 0)
        {
            sheet.Property(ImbueText.TooltipLabel, line);
        }
    }

    /// <summary>
    /// One line per installed gem with its effect and the cap of the combined total (needs the table) and, for an installed Perfecta whose
    /// identity carries one (Town only: the Raid knows the gem LootId alone), its secondary effect (Doc 25 sections 4 and 8).
    /// </summary>
    private static void AddGemEffects(Sheet sheet, WeaponGemSocket[] sockets, LootDefinitionCatalog catalog, GemEffectTable gemEffects)
    {
        for (int index = 0; index < sockets.Length; index++)
        {
            if (!sockets[index].IsOccupied ||
                !WeaponGemLootLookup.TryGetGemLoot(sockets[index].GemLootId, catalog, out LootDefinition gem))
            {
                continue;
            }

            if (GemEffectText.TryDescribeWithCap(gem.GemDefinition, gemEffects, out string effect))
            {
                sheet.Property(ResolveTitle(gem), effect);
            }

            GemInstance identity = sockets[index].Instance;
            if (identity.IsPresent && identity.HasSecondaryEffect)
            {
                sheet.Property($"{ResolveTitle(gem)} (secundario)", GemEffectText.TypeName(identity.SecondaryEffect));
            }
        }
    }

    private static bool TryGetExactGrade(float coefficient, out WeaponScalingGrade grade)
    {
        if (coefficient == 0.25f) grade = WeaponScalingGrade.E;
        else if (coefficient == 0.40f) grade = WeaponScalingGrade.D;
        else if (coefficient == 0.55f) grade = WeaponScalingGrade.C;
        else if (coefficient == 0.70f) grade = WeaponScalingGrade.B;
        else if (coefficient == 0.85f) grade = WeaponScalingGrade.A;
        else if (coefficient == 1.00f) grade = WeaponScalingGrade.S;
        else
        {
            grade = WeaponScalingGrade.None;
            return false;
        }

        return true;
    }

    private static string FormatResourceBonus(in MaximumResourceModifier modifier)
    {
        string resource = modifier.Resource switch
        {
            MaximumResourceType.Health => "Vida máxima",
            MaximumResourceType.Stamina => "Stamina máxima",
            MaximumResourceType.Mana => "Mana máximo",
            _ => "Recurso máximo"
        };
        return $"+{modifier.Amount} {resource}";
    }

    private static string FormatDamageType(DamageType damageType) => damageType switch
    {
        DamageType.Physical => "Físico",
        DamageType.Magical => "Mágico",
        DamageType.TrueDamage => "Verdadero",
        _ => damageType.ToString()
    };

    private static string FormatAttribute(CharacterAttribute attribute) => attribute switch
    {
        CharacterAttribute.Vitality => "VIT",
        CharacterAttribute.Resistance => "RES",
        CharacterAttribute.Strength => "FUE",
        CharacterAttribute.Dexterity => "DES",
        CharacterAttribute.Intelligence => "INT",
        CharacterAttribute.Luck => "SUE",
        _ => attribute.ToString()
    };

    private static string FormatNumber(float value) => value.ToString("0.##", SpanishCulture);

    private static bool IsArmorCategory(LootCategory category) =>
        category == LootCategory.Helmet ||
        category == LootCategory.Armor ||
        category == LootCategory.Gloves ||
        category == LootCategory.Boots;

    /// <summary>One resolved definition before it becomes a presentation: its status, title and, when functional, its statistics.</summary>
    private readonly struct Composed
    {
        public EquipmentTooltipPresentationStatus Status { get; }
        public string Title { get; }
        public Sheet Sheet { get; }

        private Composed(EquipmentTooltipPresentationStatus status, string title, Sheet sheet)
        {
            Status = status;
            Title = title;
            Sheet = sheet;
        }

        public static Composed Functional(string title, Sheet sheet) =>
            new(EquipmentTooltipPresentationStatus.FunctionalStatistics, title, sheet);

        public static Composed Invalid(string title) =>
            new(EquipmentTooltipPresentationStatus.InvalidEquipmentConfiguration, title, null);

        public static Composed NoStatistics(string title) =>
            new(EquipmentTooltipPresentationStatus.NoEquipmentStatistics, title, null);
    }

    /// <summary>
    /// The ordered statistics lines of one item. The flat text prints each as <c>label: value</c>; the structure keeps the
    /// properties in order and moves the requirement line into its own field.
    /// </summary>
    private sealed class Sheet
    {
        private readonly List<(bool IsRequirement, string Label, string Value)> _lines = new(12);

        public void Property(string label, string value) => _lines.Add((false, label, value));

        public void Requirement(string value) => _lines.Add((true, RequirementLabel, value));

        public string ToFlatText()
        {
            var text = new StringBuilder(160);
            for (int index = 0; index < _lines.Count; index++)
            {
                if (index > 0)
                {
                    text.AppendLine();
                }

                text.Append(_lines[index].Label).Append(": ").Append(_lines[index].Value);
            }

            return text.ToString();
        }

        public EquipmentTooltipProperty[] ToProperties()
        {
            var properties = new List<EquipmentTooltipProperty>(_lines.Count);
            foreach ((bool isRequirement, string label, string value) in _lines)
            {
                if (!isRequirement)
                {
                    properties.Add(new EquipmentTooltipProperty(label, value));
                }
            }

            return properties.ToArray();
        }

        /// <summary>The requirement text, or empty when there is none to show (no line, or "Ninguno").</summary>
        public string RequirementsOrEmpty()
        {
            foreach ((bool isRequirement, _, string value) in _lines)
            {
                if (isRequirement)
                {
                    return value == NoRequirements ? string.Empty : value;
                }
            }

            return string.Empty;
        }
    }
}
