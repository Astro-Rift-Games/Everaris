#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Linq;
using NUnit.Framework;
using UnityEditor;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// TASK-348 T5 (S8), TASK-363 (S2): an equipment piece with an elemental imbuing shows one "Imbución" line with the element and
    /// the fixed effect, never a level (damage on a weapon, resistance on a shield or an armor piece); a piece without an
    /// imbuing renders exactly as it did before. The flat body and the structured details carry the same line.
    /// </summary>
    public sealed class EquipmentTooltipImbueLineTests
    {
        private const string InstanceId = "0123456789abcdef01234567";
        private static readonly string NewLine = Environment.NewLine;

        private LootDefinitionCatalog _catalog;

        [SetUp]
        public void SetUp() =>
            _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>("Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

        private static string Name(ImbueElement element) => element switch
        {
            ImbueElement.Fire => "Fuego",
            ImbueElement.Ice => "Hielo",
            ImbueElement.Lightning => "Electricidad",
            _ => "Tóxico"
        };

        // --- A weapon: damage -------------------------------------------------------------------------------------------

        [Test]
        public void Weapon_ShowsTheImbuingAndItsNoExtraDamageNote_BetweenTheSocketsAndTheEffectiveDamage(
            [Values(ImbueElement.Fire, ImbueElement.Ice, ImbueElement.Lightning, ImbueElement.Toxic)] ImbueElement element)
        {
            string value = $"{Name(element)} (el elemento se aplica a todo el daño del golpe, sin daño adicional)";

            EquipmentTooltipPresentation presentation = BuildWeapon(new EquipmentImbue(element));

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.FunctionalStatistics));
            string[] lines = presentation.Body.Split(new[] { NewLine }, StringSplitOptions.None);
            Assert.That(lines, Does.Contain("Imbución: " + value));
            Assert.That(lines.Count(l => l.StartsWith("Imbución:")), Is.EqualTo(1), "one line, never one per field");
            int socket = Array.FindIndex(lines, l => l.StartsWith("Ranuras:"));
            int imbue = Array.FindIndex(lines, l => l.StartsWith("Imbución:"));
            int damage = Array.FindIndex(lines, l => l.StartsWith("Daño efectivo:"));
            Assert.That(socket, Is.LessThan(imbue));
            Assert.That(imbue, Is.LessThan(damage));
            Assert.That(presentation.Details.Properties, Does.Contain(new EquipmentTooltipProperty("Imbución", value)));
        }

        [Test]
        public void Weapon_ThroughTheModifiersOverload_AlsoShowsTheImbuing()
        {
            Assert.That(_catalog.TryGet("rapier", out LootDefinition definition), Is.True);
            WeaponInstanceModifiers modifiers = WeaponModifiers(definition, new EquipmentImbue(ImbueElement.Fire));

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(definition, modifiers, Attributes(), _catalog);

            Assert.That(presentation.Body, Does.Contain("Imbución: Fuego (el elemento se aplica a todo el daño del golpe, sin daño adicional)"));
        }

        [Test]
        public void Weapon_WithoutAnImbuing_ShowsNoImbuingLine_AndKeepsItsLines()
        {
            EquipmentTooltipPresentation plain = BuildWeapon(default);

            Assert.That(plain.Body, Does.Not.Contain("Imbución"));
            Assert.That(plain.Details.Properties.Select(p => p.Label), Has.None.EqualTo("Imbución"));
            string[] labels = plain.Details.Properties.Select(p => p.Label).ToArray();
            Assert.That(labels.Intersect(new[] { "Ranuras", "Daño efectivo" }), Is.EqualTo(new[] { "Ranuras", "Daño efectivo" }));
            EquipmentTooltipPresentation imbued = BuildWeapon(new EquipmentImbue(ImbueElement.Ice));
            Assert.That(imbued.Details.Properties.Where(p => p.Label != "Imbución"), Is.EqualTo(plain.Details.Properties),
                "the imbuing line is the only difference");
            Assert.That(imbued.Title, Is.EqualTo(plain.Title));
            Assert.That(imbued.Details.Value, Is.EqualTo(plain.Details.Value));
        }

        [Test]
        public void TheImbuingLine_NeverCarriesALevel_OnAnyPieceKindOrElement()
        {
            foreach (ImbueElement element in new[] { ImbueElement.Fire, ImbueElement.Ice, ImbueElement.Lightning, ImbueElement.Toxic })
            {
                var imbue = new EquipmentImbue(element);
                foreach (EquipmentTooltipPresentation presentation in new[]
                {
                    BuildWeapon(imbue), BuildPiece("shield", GemSocketPieceKind.Shield, 2, imbue),
                    BuildPiece("heavy_armor_breastplate", GemSocketPieceKind.Chest, 0, imbue)
                })
                {
                    EquipmentTooltipProperty line = presentation.Details.Properties.Single(p => p.Label == "Imbución");
                    ImbueCopyAssert.HasNoLevelWording(line.Value);
                }
            }
        }

        // --- A shield and an armor piece: resistance ------------------------------------------------------------------------

        [Test]
        public void Shield_ShowsTheImbuingAndItsResistance(
            [Values(ImbueElement.Fire, ImbueElement.Ice, ImbueElement.Lightning, ImbueElement.Toxic)] ImbueElement element)
        {
            string value = $"{Name(element)} (+15% de resistencia a {Name(element)})";

            EquipmentTooltipPresentation presentation = BuildPiece("shield", GemSocketPieceKind.Shield, 2, new EquipmentImbue(element));

            string[] lines = presentation.Body.Split(new[] { NewLine }, StringSplitOptions.None);
            Assert.That(lines, Does.Contain("Imbución: " + value));
            Assert.That(Array.FindIndex(lines, l => l.StartsWith("Ranuras:")), Is.LessThan(Array.FindIndex(lines, l => l.StartsWith("Imbución:"))));
            Assert.That(presentation.Details.Properties, Does.Contain(new EquipmentTooltipProperty("Imbución", value)));
        }

        [Test]
        public void ArmorPiece_ShowsTheImbuingAndItsResistance(
            [Values(ImbueElement.Fire, ImbueElement.Ice, ImbueElement.Lightning, ImbueElement.Toxic)] ImbueElement element)
        {
            string value = $"{Name(element)} (+15% de resistencia a {Name(element)})";

            EquipmentTooltipPresentation presentation = BuildPiece("heavy_armor_breastplate", GemSocketPieceKind.Chest, 2, new EquipmentImbue(element));

            Assert.That(presentation.Body.Split(new[] { NewLine }, StringSplitOptions.None), Does.Contain("Imbución: " + value));
            Assert.That(presentation.Details.Properties, Does.Contain(new EquipmentTooltipProperty("Imbución", value)));
        }

        [TestCase("army_ranger_hat", GemSocketPieceKind.Helmet)]
        [TestCase("army_ranger_gloves", GemSocketPieceKind.Gloves)]
        [TestCase("army_ranger_trousers", GemSocketPieceKind.Boots)]
        public void EveryOtherArmorKind_ShowsResistance(string loot, GemSocketPieceKind kind)
        {
            EquipmentTooltipPresentation presentation = BuildPiece(loot, kind, 0, new EquipmentImbue(ImbueElement.Lightning));

            Assert.That(presentation.Body, Does.Contain("Imbución: Electricidad (+15% de resistencia a Electricidad)"));
        }

        [TestCase("shield", GemSocketPieceKind.Shield)]
        [TestCase("heavy_armor_breastplate", GemSocketPieceKind.Chest)]
        public void AnImbuedPieceWithoutSockets_ShowsTheImbuing_ButNoSocketLine(string loot, GemSocketPieceKind kind)
        {
            Assert.That(_catalog.TryGet(loot, out LootDefinition definition), Is.True);
            string definitionOnly = EquipmentTooltipPresentationBuilder.Build(definition).Body;

            EquipmentTooltipPresentation presentation = BuildPiece(loot, kind, 0, new EquipmentImbue(ImbueElement.Ice));

            Assert.That(presentation.Body, Is.EqualTo(definitionOnly + NewLine + "Imbución: Hielo (+15% de resistencia a Hielo)"));
            Assert.That(presentation.Body, Does.Not.Contain("Ranuras"));
        }

        // --- Regression: a piece without an imbuing renders as before -------------------------------------------------------

        [TestCase("shield", GemSocketPieceKind.Shield)]
        [TestCase("heavy_armor_breastplate", GemSocketPieceKind.Chest)]
        public void APieceWithoutSocketsNorImbuing_KeepsTheDefinitionOnlyPresentation(string loot, GemSocketPieceKind kind)
        {
            Assert.That(_catalog.TryGet(loot, out LootDefinition definition), Is.True);
            EquipmentTooltipPresentation definitionOnly = EquipmentTooltipPresentationBuilder.Build(definition);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(definition, new EquipmentInstance(InstanceId), Attributes(), _catalog);

            Assert.That(presentation.Body, Is.EqualTo(definitionOnly.Body));
            Assert.That(presentation.Details, Is.EqualTo(definitionOnly.Details));
        }

        [TestCase("shield", GemSocketPieceKind.Shield, 4)]
        [TestCase("heavy_armor_breastplate", GemSocketPieceKind.Chest, 5)]
        public void APieceWithSocketsAndNoImbuing_KeepsExactlyItsSocketLine(string loot, GemSocketPieceKind kind, int maximum)
        {
            Assert.That(_catalog.TryGet(loot, out LootDefinition definition), Is.True);
            string definitionOnly = EquipmentTooltipPresentationBuilder.Build(definition).Body;

            EquipmentTooltipPresentation presentation = BuildPiece(loot, kind, 2, default);

            Assert.That(presentation.Body, Is.EqualTo(definitionOnly + NewLine + $"Ranuras: 2/{maximum} (2 libres)"));
        }

        // --- Fixture ---------------------------------------------------------------------------------------------------------

        private EquipmentTooltipPresentation BuildWeapon(EquipmentImbue imbue)
        {
            Assert.That(_catalog.TryGet("rapier", out LootDefinition definition), Is.True);
            var instance = new EquipmentInstance(InstanceId, WeaponModifiers(definition, imbue));
            return EquipmentTooltipPresentationBuilder.Build(definition, instance, Attributes(), _catalog);
        }

        private EquipmentTooltipPresentation BuildPiece(string loot, GemSocketPieceKind kind, int sockets, EquipmentImbue imbue)
        {
            Assert.That(_catalog.TryGet(loot, out LootDefinition definition), Is.True, loot);
            GemSocketSet set = default;
            if (sockets > 0) Assert.That(GemSocketSet.TryCreate(kind, sockets, out set, out string error), Is.True, error);
            var instance = new EquipmentInstance(InstanceId, null, 0, set, imbue, imbue.IsPresent ? kind : null);
            return EquipmentTooltipPresentationBuilder.Build(definition, instance, Attributes(), _catalog);
        }

        private static WeaponInstanceModifiers WeaponModifiers(LootDefinition definition, EquipmentImbue imbue)
        {
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, 2, out GemSocketSet set, out string error), Is.True, error);
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, definition.WeaponDefinition.NaturalScalingAttribute, set,
                out WeaponInstanceModifiers modifiers, out error), Is.True, error);
            if (!imbue.IsPresent) return modifiers;
            Assert.That(modifiers.TryWithImbue(imbue, out WeaponInstanceModifiers imbued, out error), Is.True, error);
            return imbued;
        }

        private static CharacterAttributeState Attributes()
        {
            Assert.That(CharacterAttributeState.TryCreate(0, 0, 0, 0, 0, 0, 0, out CharacterAttributeState state), Is.True);
            return state;
        }
    }
}
#endif
