#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    public sealed class TownCharacterStatisticsLinesTests
    {
        private static TownCharacterStatisticsPresentation Create(
            TownStatBreakdown? health = null,
            int physicalDefense = 0,
            float physicalMitigation = 0f,
            int magicalDefense = 0,
            float magicalMitigation = 0f,
            float loot = 0f,
            TownWeaponStatistics[] weapons = null,
            GemEffectTotals gemEffects = default) => new(
            health ?? new TownStatBreakdown(125, 0),
            new TownStatBreakdown(100, 0),
            new TownStatBreakdown(100, 0),
            physicalDefense,
            magicalDefense,
            physicalMitigation,
            magicalMitigation,
            loot,
            weapons ?? new TownWeaponStatistics[0],
            new TownEquipmentSlotEntry[0],
            gemEffects);

        private static TownStatLine Find(IReadOnlyList<TownStatLine> lines, string label) =>
            lines.Single(line => line.Label == label);

        [Test]
        public void Sections_AppearInSheetOrder()
        {
            IReadOnlyList<TownStatLine> lines = TownCharacterStatisticsLines.Build(Create());

            Assert.That(
                lines.Where(line => line.Kind == TownStatLineKind.Header).Select(line => line.Label),
                Is.EqualTo(new[] { "Recursos", "Defensa", "Armas", "Utilidad" }));
        }

        [Test]
        public void CoreResources_ShowTotalsAndTheEquipmentBonusOnlyWhenItIsNotZero()
        {
            IReadOnlyList<TownStatLine> lines = TownCharacterStatisticsLines.Build(
                Create(health: new TownStatBreakdown(125, 20)));

            TownStatLine health = Find(lines, "Vida máxima");
            Assert.That(health.Value, Is.EqualTo("145"));
            Assert.That(health.Detail, Is.EqualTo("+20 por equipamiento"));
            TownStatLine stamina = Find(lines, "Stamina máxima");
            Assert.That(stamina.Value, Is.EqualTo("100"));
            Assert.That(stamina.Detail, Is.Empty);
            Assert.That(Find(lines, "Mana máximo").Value, Is.EqualTo("100"));
        }

        [Test]
        public void NegativeEquipmentContribution_IsShownWithItsSign()
        {
            IReadOnlyList<TownStatLine> lines = TownCharacterStatisticsLines.Build(
                Create(health: new TownStatBreakdown(125, -5)));

            Assert.That(Find(lines, "Vida máxima").Value, Is.EqualTo("120"));
            Assert.That(Find(lines, "Vida máxima").Detail, Is.EqualTo("-5 por equipamiento"));
        }

        [Test]
        public void Defense_ShowsValueAndMitigation()
        {
            IReadOnlyList<TownStatLine> lines = TownCharacterStatisticsLines.Build(
                Create(physicalDefense: 100, physicalMitigation: 50f, magicalDefense: 30, magicalMitigation: 23.0769f));

            Assert.That(Find(lines, "Defensa física").Value, Is.EqualTo("100"));
            Assert.That(Find(lines, "Defensa física").Detail, Is.EqualTo("50% de reducción"));
            Assert.That(Find(lines, "Defensa mágica").Value, Is.EqualTo("30"));
            Assert.That(Find(lines, "Defensa mágica").Detail, Is.EqualTo("23.1% de reducción"));
        }

        [Test]
        public void NoWeapons_ShowsANote()
        {
            IReadOnlyList<TownStatLine> lines = TownCharacterStatisticsLines.Build(Create());

            Assert.That(
                lines.Any(line => line.Kind == TownStatLineKind.Note && line.Label == "Sin armas equipadas"),
                Is.True);
        }

        [Test]
        public void Weapon_ShowsEffectiveDamageWithSlotTypeAndBaseOnlyWhenScaled()
        {
            var scaled = new TownWeaponStatistics(
                EquipmentSlot.WeaponSetAMainHand, new LootId("arming_sword"), "Arming Sword",
                DamageType.Physical, 30f, 34f);
            var unscaled = new TownWeaponStatistics(
                EquipmentSlot.WeaponSetBMainHand, new LootId("magic_wand"), "Magic Wand",
                DamageType.Magical, 22f, 22f);

            IReadOnlyList<TownStatLine> lines = TownCharacterStatisticsLines.Build(
                Create(weapons: new[] { scaled, unscaled }));

            TownStatLine sword = Find(lines, "Arming Sword");
            Assert.That(sword.Value, Is.EqualTo("34"));
            Assert.That(sword.Detail, Is.EqualTo("Set A / Mano principal · Físico · base 30"));
            TownStatLine wand = Find(lines, "Magic Wand");
            Assert.That(wand.Value, Is.EqualTo("22"));
            Assert.That(wand.Detail, Is.EqualTo("Set B / Mano principal · Mágico"));
            Assert.That(
                lines.Any(line => line.Kind == TownStatLineKind.Note),
                Is.False,
                "The empty-weapons note must only appear without weapons.");
        }

        // TASK-345 T5 (S6): the gem effects that change a stat get their own rows under the section of that stat.
        [Test]
        public void GemEffects_AreShownUnderTheirSectionWithTheirValueAndSource()
        {
            var effects = new GemEffectTotals(25f, 18f, 60f, 0.10f, 0.045f, 0.05f, 0.035f, 0.08f, 0.065f);

            IReadOnlyList<TownStatLine> lines = TownCharacterStatisticsLines.Build(Create(gemEffects: effects));

            Assert.That(Section(lines, "Defensa"), Is.EqualTo(new[]
            {
                "Defensa física", "Defensa mágica", "Protección física", "Protección mágica", "Reducción de costo de bloqueo"
            }));
            Assert.That(Section(lines, "Armas"), Is.EqualTo(new[] { "Sin armas equipadas", "Velocidad de ataque" }));
            Assert.That(Section(lines, "Utilidad"), Is.EqualTo(new[] { "Velocidad de sprint", "Reducción de costo de Mana", "Bonus de Loot" }));
            AssertGemLine(lines, "Velocidad de ataque", "+10%");
            AssertGemLine(lines, "Velocidad de sprint", "+4.5%");
            AssertGemLine(lines, "Protección física", "5%");
            AssertGemLine(lines, "Protección mágica", "3.5%");
            AssertGemLine(lines, "Reducción de costo de bloqueo", "8%");
            AssertGemLine(lines, "Reducción de costo de Mana", "6.5%");
        }

        [Test]
        public void GemEffects_ShowOnlyTheStatsTheyChange()
        {
            IReadOnlyList<TownStatLine> lines = TownCharacterStatisticsLines.Build(
                Create(gemEffects: new GemEffectTotals(0f, 0f, 0f, 0f, 0f, 0f, 0.05f, 0f, 0f)));

            Assert.That(Section(lines, "Defensa"), Is.EqualTo(new[] { "Defensa física", "Defensa mágica", "Protección mágica" }));
            Assert.That(Section(lines, "Armas"), Is.EqualTo(new[] { "Sin armas equipadas" }));
            Assert.That(Section(lines, "Utilidad"), Is.EqualTo(new[] { "Bonus de Loot" }));
        }

        [Test]
        public void GemEffects_AreShownAsTheCappedTotalsTheyAre()
        {
            IReadOnlyList<TownStatLine> lines = TownCharacterStatisticsLines.Build(
                Create(gemEffects: new GemEffectTotals(0f, 0f, 0f, 0.40f, 0.20f, 0f, 0f, 0.40f, 0.40f)));

            AssertGemLine(lines, "Velocidad de ataque", "+40%");
            AssertGemLine(lines, "Velocidad de sprint", "+20%");
            AssertGemLine(lines, "Reducción de costo de bloqueo", "40%");
            AssertGemLine(lines, "Reducción de costo de Mana", "40%");
        }

        [Test]
        public void WithoutGemEffects_TheSheetKeepsItsPreviousRows()
        {
            IReadOnlyList<TownStatLine> lines = TownCharacterStatisticsLines.Build(Create());

            Assert.That(lines.Select(line => line.Label), Is.EqualTo(new[]
            {
                "Recursos", "Vida máxima", "Stamina máxima", "Mana máximo",
                "Defensa", "Defensa física", "Defensa mágica",
                "Armas", "Sin armas equipadas",
                "Utilidad", "Bonus de Loot"
            }));
        }

        private static string[] Section(IReadOnlyList<TownStatLine> lines, string header)
        {
            int start = -1;
            for (int index = 0; index < lines.Count; index++)
            {
                if (lines[index].Kind == TownStatLineKind.Header && lines[index].Label == header) start = index + 1;
            }

            Assert.That(start, Is.GreaterThan(0), header);
            var labels = new List<string>();
            for (int index = start; index < lines.Count && lines[index].Kind != TownStatLineKind.Header; index++)
                labels.Add(lines[index].Label);
            return labels.ToArray();
        }

        private static void AssertGemLine(IReadOnlyList<TownStatLine> lines, string label, string value)
        {
            TownStatLine line = Find(lines, label);
            Assert.That(line.Kind, Is.EqualTo(TownStatLineKind.Stat));
            Assert.That(line.Value, Is.EqualTo(value));
            Assert.That(line.Detail, Is.EqualTo("por gemas"));
        }

        [Test]
        public void LootBonus_IsShownAsAPercentage()
        {
            IReadOnlyList<TownStatLine> lines = TownCharacterStatisticsLines.Build(Create(loot: 12.5f));

            Assert.That(Find(lines, "Bonus de Loot").Value, Is.EqualTo("12.5%"));
        }

        [Test]
        public void Formatting_DoesNotDependOnTheCurrentCulture()
        {
            System.Globalization.CultureInfo previous = System.Globalization.CultureInfo.CurrentCulture;
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("es-AR");
            try
            {
                IReadOnlyList<TownStatLine> lines = TownCharacterStatisticsLines.Build(Create(loot: 12.5f));

                Assert.That(Find(lines, "Bonus de Loot").Value, Is.EqualTo("12.5%"));
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = previous;
            }
        }
    }
}
#endif
