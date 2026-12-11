#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Combat
{
    /// <summary>
    /// TASK-348 S3: "Las armas no imbuidas no cambian su daño", and the target adjusts that same hit damage (TASK-367).
    /// The hit damage of a weapon unit must not depend on what else its record carries. Before this task only the all-zero record took
    /// the template scaling, so a unit with sockets (and now with an imbuing) but no scaling modifier of its own decoded to zero
    /// scaling: whenever the template scales it dealt less than the same weapon without them. All current production weapons have
    /// coefficient 0, so the divergence could not show in game yet; these tests give a production sword a scaling template (the
    /// Strength B grade, 0.70) through the serialized field, as the legacy-scaling tests do, so the difference is observable. The
    /// records are built with the production encoders, never with hand-set bits.
    /// </summary>
    public sealed class ElementalWeaponHitDamageTests
    {
        // floor(30 x (1 + 20 / 100 x 0.70)) = floor(34.2) for the scaling template; floor(30 x (1 + 20 / 100 x 0.85)) = floor(35.1) for grade A.
        private const float BaseDamage = 30f;
        private const float TemplateScalingDamage = 34f;
        private const float GradeADamage = 35f;

        private static LootDefinitionCatalog Catalog => AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
            "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

        private LootDefinition _sword;
        private WeaponDefinition _scalingTemplate;
        private CharacterAttributeState _attributes;

        [SetUp]
        public void SetUp()
        {
            Assert.That(Catalog.TryGet("arming_sword", out _sword), Is.True);
            Assert.That(_sword.WeaponDefinition.BaseDamage, Is.EqualTo(BaseDamage), "The expected values below assume the sword base damage.");
            Assert.That(_sword.WeaponDefinition.NaturalScalingAttribute, Is.EqualTo(CharacterAttribute.Strength));
            _scalingTemplate = Object.Instantiate(_sword.WeaponDefinition);
            typeof(WeaponDefinition).GetField("_offensiveScaling", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(_scalingTemplate, new WeaponOffensiveScaling(CharacterAttribute.Strength, 0.70f));
            Assert.That(CharacterAttributeState.TryCreate(0, 0, 20, 0, 0, 0, 0, out _attributes), Is.True);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_scalingTemplate);

        // ---- the records, through the production encoders --------------------------------------------------------------------------

        private EquipmentUnitNetworkData Record(WeaponScalingModifier primary = default, int sockets = 0, string gemId = null,
            EquipmentImbue imbue = default)
        {
            var list = new System.Collections.Generic.List<WeaponGemSocket>();
            for (int index = 0; index < sockets; index++)
            {
                WeaponGemSocket socket = default;
                if (index == 0 && gemId != null)
                    Assert.That(WeaponGemSocket.TryCreateOccupied(Gem(gemId).LootId, out socket, out string socketError), Is.True, socketError);
                list.Add(socket);
            }

            GemSocketSet set = default;
            if (sockets > 0) Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, list, out set, out string setError), Is.True, setError);
            Assert.That(WeaponInstanceModifiers.TryCreate(primary, default, CharacterAttribute.Strength, set, imbue,
                out WeaponInstanceModifiers modifiers, out string error), Is.True, error);
            var entry = new LootEntry(_sword.LootId, 1, modifiers, isEquipmentUnit: true);
            Assert.That(entry.TryToUnitRecord(_sword, Catalog, out EquipmentUnitNetworkData record, out error), Is.True, error);
            return record;
        }

        private static LootDefinition Gem(string id)
        {
            Assert.That(Catalog.TryGet(id, out LootDefinition gem), Is.True, id);
            return gem;
        }

        private static WeaponScalingModifier GradeA()
        {
            Assert.That(WeaponScalingModifier.TryCreate(CharacterAttribute.Strength, WeaponScalingGrade.A, out WeaponScalingModifier primary,
                out string error), Is.True, error);
            return primary;
        }

        private float Damage(WeaponDefinition weapon, EquipmentUnitNetworkData record)
        {
            Assert.That(PlayerWeaponEquipmentNetworkController.TryResolveWeaponHitDamage(weapon, record, Catalog, _attributes, out float damage),
                Is.True);
            return damage;
        }

        // ---- the plain weapon is the reference ---------------------------------------------------------------------------------------

        [Test]
        public void ThePlainRecord_DealsTheDamageOfTheTemplateProjection()
        {
            Assert.That(Damage(_scalingTemplate, default), Is.EqualTo(TemplateScalingDamage));
            Assert.That(Damage(_sword.WeaponDefinition, default), Is.EqualTo(BaseDamage), "A template without scaling deals its base damage.");
        }

        // ---- an imbuing never changes the hit damage -----------------------------------------------------------------------------------

        [TestCase(ImbueElement.Fire)]
        [TestCase(ImbueElement.Ice)]
        [TestCase(ImbueElement.Lightning)]
        [TestCase(ImbueElement.Toxic)]
        public void AnImbuedWeapon_DealsExactlyTheDamageItDealtBeforeTheImbuing(ImbueElement element)
        {
            EquipmentUnitNetworkData imbued = Record(imbue: new EquipmentImbue(element));

            Assert.That(imbued.IsEmpty, Is.False, "An imbued unit is not the plain record: this is the case that used to lose the scaling.");
            Assert.That(Damage(_scalingTemplate, imbued), Is.EqualTo(Damage(_scalingTemplate, default)));
            Assert.That(Damage(_scalingTemplate, imbued), Is.EqualTo(TemplateScalingDamage));
            Assert.That(Damage(_sword.WeaponDefinition, imbued), Is.EqualTo(BaseDamage), "And a template without scaling is unchanged too.");
        }

        [Test]
        public void AnImbuedAndSocketedWeapon_DealsTheDamageOfThePlainWeapon()
        {
            EquipmentUnitNetworkData record = Record(sockets: 2, gemId: "GEM_FORTITUDE_FRAGMENT", imbue: new EquipmentImbue(ImbueElement.Ice));

            Assert.That(Damage(_scalingTemplate, record), Is.EqualTo(TemplateScalingDamage));
        }

        // ---- pre-existing defect: a weapon with sockets only ---------------------------------------------------------------------------------

        [Test]
        public void AWeaponWithEmptySockets_DealsTheDamageOfThePlainWeapon()
        {
            EquipmentUnitNetworkData record = Record(sockets: 2);

            Assert.That(record.IsEmpty, Is.False);
            Assert.That(Damage(_scalingTemplate, record), Is.EqualTo(Damage(_scalingTemplate, default)),
                "Sockets are not scaling: a weapon never loses its template scaling because it has them.");
        }

        [Test]
        public void AWeaponWithAGemInASocket_DealsTheDamageOfThePlainWeapon()
        {
            EquipmentUnitNetworkData record = Record(sockets: 2, gemId: "GEM_FORTITUDE_FRAGMENT");

            Assert.That(Damage(_scalingTemplate, record), Is.EqualTo(TemplateScalingDamage));
            Assert.That(Damage(_sword.WeaponDefinition, record), Is.EqualTo(BaseDamage));
        }

        // ---- a unit with scaling of its own keeps it ------------------------------------------------------------------------------------------

        [Test]
        public void AWeaponWithItsOwnScaling_KeepsIt_ImbuedOrNot()
        {
            EquipmentUnitNetworkData own = Record(primary: GradeA());
            EquipmentUnitNetworkData ownAndImbued = Record(primary: GradeA(), sockets: 1, imbue: new EquipmentImbue(ImbueElement.Fire));

            Assert.That(Damage(_scalingTemplate, own), Is.EqualTo(GradeADamage), "The unit's own grade wins over the template.");
            Assert.That(Damage(_scalingTemplate, ownAndImbued), Is.EqualTo(GradeADamage));
            Assert.That(Damage(_sword.WeaponDefinition, ownAndImbued), Is.EqualTo(GradeADamage));
        }

        // ---- the target adjusts that same damage (TASK-367) ---------------------------------------------------------------------------------------

        [Test]
        public void TheTargetAdjustsTheWholeHitDamage_WithNoExtraComponent()
        {
            float plainHit = Damage(_scalingTemplate, default);
            float imbuedHit = Damage(_scalingTemplate, Record(imbue: new EquipmentImbue(ImbueElement.Fire)));
            var request = new DamageRequest(new EntityId(1), new EntityId(2), imbuedHit, DamageType.Physical, Vector2.right, Vector2.zero, 1,
                elementalElement: ImbueElement.Fire);

            Assert.That(imbuedHit, Is.EqualTo(plainHit));
            Assert.That(ElementalDamageRules.Adjust(request, ElementalDamageRules.GetMultiplier(1f, 0f)).Amount, Is.EqualTo(34f), "Normal x1 deals the weapon hit.");
            Assert.That(ElementalDamageRules.Adjust(request, ElementalDamageRules.GetMultiplier(2f, 0f)).Amount, Is.EqualTo(68f), "Vulnerable x2 doubles the whole 34.");
        }

        // ---- a record that cannot be decoded -------------------------------------------------------------------------------------------------------

        [Test]
        public void ARecordThatCannotBeDecoded_DealsNoDamage_AndIsNeverReadAsPlain()
        {
            // Reserved bit 15 of word 0: no encoder writes it.
            EquipmentUnitNetworkData broken = EquipmentUnitNetworkData.FromWords(1 << 15, 0);

            Assert.That(PlayerWeaponEquipmentNetworkController.TryResolveWeaponHitDamage(_scalingTemplate, broken, Catalog, _attributes,
                out float damage), Is.False);
            Assert.That(damage, Is.Zero);
            Assert.That(PlayerWeaponEquipmentNetworkController.TryResolveWeaponHitDamage(null, default, Catalog, _attributes, out damage), Is.False);
        }
    }
}
#endif
