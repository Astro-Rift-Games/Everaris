#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Utils;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Presentation.Enhancement
{
    /// <summary>
    /// Equipment enhancement visuals (S1-S4): the overlay presenter mirrors the renderer it decorates, rebuilds its looks only when
    /// the replicated equipment changes, and never touches the base renderer or its color.
    /// </summary>
    public sealed class PlayerEquipmentEnhancementPresenterTests
    {
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

        private readonly List<Object> _created = new();
        private readonly List<LootDefinition> _definitions = new();
        private LootDefinitionCatalog _catalog;
        private EquipmentEnhancementProfile _profile;
        private LootDefinition _sword, _otherSword, _helmet;
        private FakeSource _source;
        private GameObject _root;
        private Rig _mainHand;
        private Rig _helmetRig;
        private PlayerEquipmentEnhancementPresenter _presenter;
        private Sprite _spriteA, _spriteB;

        [SetUp]
        public void SetUp()
        {
            _sword = Piece("PIECE_SWORD", LootCategory.Weapon, withWeapon: true);
            _otherSword = Piece("PIECE_SWORD_B", LootCategory.Weapon, withWeapon: true);
            _helmet = Piece("PIECE_HELMET", LootCategory.Helmet);
            foreach (GemType type in new[] { GemType.Mana, GemType.Fortitude })
            {
                Assert.That(GemCatalogRules.TryGetEntry(type, GemSize.Fragment, out GemCatalogEntry entry), Is.True);
                GemDefinition gem = Own(ScriptableObject.CreateInstance<GemDefinition>());
                SetField(gem, "_type", type);
                SetField(gem, "_size", GemSize.Fragment);
                LootDefinition loot = Own(ScriptableObject.CreateInstance<LootDefinition>());
                SetField(loot, "_id", entry.Id);
                SetField(loot, "_displayName", entry.DisplayName);
                SetField(loot, "_category", LootCategory.Resource);
                SetField(loot, "_gemDefinition", gem);
                _definitions.Add(loot);
            }

            _catalog = Own(ScriptableObject.CreateInstance<LootDefinitionCatalog>());
            SetField(_catalog, "_definitions", _definitions);
            _profile = Own(ScriptableObject.CreateInstance<EquipmentEnhancementProfile>());
            _source = new FakeSource { LootCatalog = _catalog };
            _spriteA = Own(Sprite.Create(Own(new Texture2D(4, 4)), new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f)));
            _spriteB = Own(Sprite.Create(Own(new Texture2D(8, 8)), new Rect(0, 0, 8, 8), new Vector2(0.5f, 0.5f)));

            _root = new GameObject("EnhancementPresenterRoot");
            _root.SetActive(false);
            _mainHand = new Rig(_root, "MainHand", withAura: true);
            _helmetRig = new Rig(_root, "Helmet", withAura: false);
            _presenter = _root.AddComponent<PlayerEquipmentEnhancementPresenter>();
            _presenter.Configure(_source, _profile, new[]
            {
                new EquipmentEnhancementTarget(EquipmentEnhancementTargetKind.MainHand, _mainHand.Base, _mainHand.Overlay, _mainHand.Aura),
                new EquipmentEnhancementTarget(EquipmentEnhancementTargetKind.Helmet, _helmetRig.Base, _helmetRig.Overlay)
            });
            _root.SetActive(true);
            _mainHand.Base.sprite = _spriteA;
            _helmetRig.Base.sprite = _spriteA;
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_root);
            for (int index = _created.Count - 1; index >= 0; index--)
                if (_created[index] != null) Object.DestroyImmediate(_created[index]);
            _created.Clear();
            _definitions.Clear();
        }

        [Test]
        public void Overlay_MirrorsTheBaseSpriteFlipAndSorting_AlsoAfterTheBaseSpriteChanges()
        {
            Equip(EquipmentSlot.WeaponSetAMainHand, _sword, WeaponRecord(WeaponScalingGrade.A, ImbueElement.None));
            _source.ActiveSet = WeaponSetSlot.SetA;
            _mainHand.Base.flipX = true;
            _mainHand.Base.flipY = false;
            _mainHand.Base.sortingOrder = 20;

            _presenter.PresentFrame();

            Assert.That(_mainHand.Overlay.enabled, Is.True);
            Assert.That(_mainHand.Overlay.sprite, Is.SameAs(_spriteA));
            Assert.That(_mainHand.Overlay.flipX, Is.True);
            Assert.That(_mainHand.Overlay.flipY, Is.False);
            Assert.That(_mainHand.Overlay.sortingOrder, Is.EqualTo(EquipmentEnhancementSortingRule.ResolveOverlaySortingOrder(20)));
            Assert.That(_mainHand.Overlay.sortingLayerID, Is.EqualTo(_mainHand.Base.sortingLayerID));

            // An attack sprite animation swaps the base sprite every frame; the overlay follows the same frame.
            _mainHand.Base.sprite = _spriteB;
            _mainHand.Base.flipX = false;
            _mainHand.Base.flipY = true;
            _mainHand.Base.sortingOrder = -10;
            _presenter.PresentFrame();

            Assert.That(_mainHand.Overlay.sprite, Is.SameAs(_spriteB));
            Assert.That(_mainHand.Overlay.flipX, Is.False);
            Assert.That(_mainHand.Overlay.flipY, Is.True);
            Assert.That(_mainHand.Overlay.sortingOrder, Is.EqualTo(EquipmentEnhancementSortingRule.ResolveOverlaySortingOrder(-10)));
        }

        [Test]
        public void Overlay_IsHidden_WheneverTheBaseIsDisabledOrHasNoSprite()
        {
            Equip(EquipmentSlot.WeaponSetAMainHand, _sword, WeaponRecord(WeaponScalingGrade.A, ImbueElement.None));
            _source.ActiveSet = WeaponSetSlot.SetA;
            _presenter.PresentFrame();
            Assert.That(_mainHand.Overlay.enabled, Is.True);

            _mainHand.Base.enabled = false;
            _presenter.PresentFrame();
            Assert.That(_mainHand.Overlay.enabled, Is.False, "held visuals are hidden, for example while Downed");

            _mainHand.Base.enabled = true;
            _presenter.PresentFrame();
            Assert.That(_mainHand.Overlay.enabled, Is.True);

            _mainHand.Base.sprite = null;
            _presenter.PresentFrame();
            Assert.That(_mainHand.Overlay.enabled, Is.False, "an empty hand has no sprite to decorate");
        }

        [Test]
        public void PlainPiece_KeepsItsOverlayDisabled_EvenWhenItsBaseIsShown()
        {
            Equip(EquipmentSlot.Helmet, _helmet, default);

            _presenter.PresentFrame();

            Assert.That(_helmetRig.Base.enabled, Is.True);
            Assert.That(_helmetRig.Overlay.enabled, Is.False);
        }

        [Test]
        public void DefaultOutfitWithoutAnEquippedSlot_ShowsNoEnhancement()
        {
            // The armor presenter shows the default outfit with the slot empty: the base is on, there is no unit to read.
            _presenter.PresentFrame();

            Assert.That(_helmetRig.Base.enabled, Is.True);
            Assert.That(_helmetRig.Overlay.enabled, Is.False);
        }

        [Test]
        public void TheLook_IsRebuiltOnARevisionChange_AndOnlyThen()
        {
            Equip(EquipmentSlot.Helmet, _helmet, default);
            _presenter.PresentFrame();
            int rebuilds = _presenter.RebuildCount;
            Assert.That(rebuilds, Is.GreaterThan(0));

            // The slot changes but the revision does not: nothing is read again.
            Equip(EquipmentSlot.Helmet, _helmet, PieceRecord(GemSocketPieceKind.Helmet, 2, ImbueElement.None));
            _presenter.PresentFrame();
            _presenter.PresentFrame();
            Assert.That(_presenter.RebuildCount, Is.EqualTo(rebuilds), "no rebuild while nothing changed");
            Assert.That(_helmetRig.Overlay.enabled, Is.False);

            _source.Revision++;
            _presenter.PresentFrame();

            Assert.That(_presenter.RebuildCount, Is.EqualTo(rebuilds + 1));
            Assert.That(_helmetRig.Overlay.enabled, Is.True);
        }

        [Test]
        public void TheLook_IsRebuiltWhenTheActiveWeaponSetChanges_WithTheSameRevision()
        {
            Equip(EquipmentSlot.WeaponSetAMainHand, _sword, WeaponRecord(WeaponScalingGrade.S, ImbueElement.Fire));
            Equip(EquipmentSlot.WeaponSetBMainHand, _otherSword, default);
            _source.ActiveSet = WeaponSetSlot.SetA;
            _presenter.PresentFrame();
            Assert.That(_mainHand.Overlay.enabled, Is.True);
            int rebuilds = _presenter.RebuildCount;

            _source.ActiveSet = WeaponSetSlot.SetB;
            _presenter.PresentFrame();

            Assert.That(_presenter.RebuildCount, Is.EqualTo(rebuilds + 1));
            Assert.That(_mainHand.Overlay.enabled, Is.False, "the plain sword of Set B shows nothing");

            _source.ActiveSet = WeaponSetSlot.None;
            _presenter.PresentFrame();
            Assert.That(_mainHand.Overlay.enabled, Is.False, "no active set, no weapon in hand");
        }

        [Test]
        public void UnreadableEquipment_ShowsNothing_AndRebuildsAsSoonAsItIsReadable()
        {
            Equip(EquipmentSlot.Helmet, _helmet, PieceRecord(GemSocketPieceKind.Helmet, 3, ImbueElement.None));
            _source.IsReadable = false;
            _presenter.PresentFrame();
            Assert.That(_helmetRig.Overlay.enabled, Is.False);

            _source.IsReadable = true;
            _presenter.PresentFrame();

            Assert.That(_helmetRig.Overlay.enabled, Is.True, "spawning does not have to change the revision");
        }

        [Test]
        public void ImbuedWeapon_PlaysAnAuraInTheElementColor_AndStopsWhileTheWeaponIsHidden()
        {
            Equip(EquipmentSlot.WeaponSetAMainHand, _sword, WeaponRecord(WeaponScalingGrade.None, ImbueElement.Ice));
            _source.ActiveSet = WeaponSetSlot.SetA;
            Assert.That(_profile.TryGetImbueColor(ImbueElement.Ice, out Color ice), Is.True);

            _presenter.PresentFrame();

            Assert.That(_mainHand.Aura.isPlaying, Is.True);
            Color aura = _mainHand.Aura.main.startColor.color;
            Assert.That(aura.r, Is.EqualTo(ice.r).Within(0.001f));
            Assert.That(aura.g, Is.EqualTo(ice.g).Within(0.001f));
            Assert.That(aura.b, Is.EqualTo(ice.b).Within(0.001f));
            Assert.That(_mainHand.AuraRenderer.sortingOrder, Is.EqualTo(_mainHand.Overlay.sortingOrder));

            _mainHand.Base.enabled = false;
            _presenter.PresentFrame();

            Assert.That(_mainHand.Aura.isPlaying, Is.False);
        }

        [Test]
        public void UnimbuedWeapon_HasNoAura()
        {
            Equip(EquipmentSlot.WeaponSetAMainHand, _sword, WeaponRecord(WeaponScalingGrade.B, ImbueElement.None));
            _source.ActiveSet = WeaponSetSlot.SetA;

            _presenter.PresentFrame();

            Assert.That(_mainHand.Aura.isPlaying, Is.False);
        }

        [Test]
        public void TheLook_ReachesTheOverlayThroughAMaterialPropertyBlock()
        {
            Equip(EquipmentSlot.WeaponSetAMainHand, _sword,
                WeaponRecord(WeaponScalingGrade.S, ImbueElement.Fire, Gem(GemType.Mana), Gem(GemType.Fortitude)));
            _source.ActiveSet = WeaponSetSlot.SetA;
            Assert.That(_profile.TryGetImbueColor(ImbueElement.Fire, out Color fire), Is.True);
            Assert.That(_profile.TryGetGemColor(GemType.Mana, out Color mana), Is.True);
            Assert.That(_profile.TryGetGemColor(GemType.Fortitude, out Color fortitude), Is.True);

            _presenter.PresentFrame();

            var block = new MaterialPropertyBlock();
            _mainHand.Overlay.GetPropertyBlock(block);
            Assert.That(block.GetColor("_RimColor"), Is.EqualTo(fire).Using(ColorEqualityComparer.Instance));
            Assert.That(block.GetFloat("_RimIntensity"), Is.GreaterThan(0f));
            Assert.That(block.GetFloat("_ShineIntensity"), Is.EqualTo(_profile.GetGradeShine(WeaponScalingGrade.S).Intensity).Within(1e-5f));
            Assert.That(block.GetFloat("_ShinePeriod"), Is.EqualTo(_profile.GetGradeShine(WeaponScalingGrade.S).PeriodSeconds).Within(1e-5f));
            Assert.That(block.GetFloat("_GlintCount"), Is.EqualTo(2f));
            Assert.That(block.GetColor("_GemColor0"), Is.EqualTo(mana).Using(ColorEqualityComparer.Instance));
            Assert.That(block.GetColor("_GemColor1"), Is.EqualTo(fortitude).Using(ColorEqualityComparer.Instance));
        }

        [Test]
        public void TheLook_IsDecodedWithTheCatalogOfItsSource_AlsoAfterTheSourceReplacesIt()
        {
            _source.ActiveSet = WeaponSetSlot.SetA;
            Equip(EquipmentSlot.WeaponSetAMainHand, _sword,
                WeaponRecord(WeaponScalingGrade.B, ImbueElement.None, Gem(GemType.Mana), Gem(GemType.Fortitude)));
            _presenter.PresentFrame();
            Assert.That(ReadColor(_mainHand, "_GemColor0"), Is.EqualTo(GemColor(GemType.Mana)).Using(ColorEqualityComparer.Instance));

            // The owner swaps its catalog (an extra entry that sorts first shifts every index) and re-encodes: the catalog indices now
            // mean something else, and only the catalog the owner encoded with decodes them back to the same gems.
            LootDefinitionCatalog replacement = Own(ScriptableObject.CreateInstance<LootDefinitionCatalog>());
            LootDefinition shifter = Own(ScriptableObject.CreateInstance<LootDefinition>());
            SetField(shifter, "_id", "000_SHIFTS_EVERY_INDEX");
            SetField(shifter, "_displayName", "shift");
            SetField(shifter, "_category", LootCategory.Resource);
            var shifted = new List<LootDefinition>(_definitions) { shifter };
            SetField(replacement, "_definitions", shifted);
            _source.LootCatalog = replacement;
            Equip(EquipmentSlot.WeaponSetAMainHand, _sword,
                WeaponRecordFor(replacement, WeaponScalingGrade.B, ImbueElement.None, Gem(GemType.Mana), Gem(GemType.Fortitude)));
            _source.Revision++;
            _presenter.PresentFrame();

            Assert.That(ReadColor(_mainHand, "_GemColor0"), Is.EqualTo(GemColor(GemType.Mana)).Using(ColorEqualityComparer.Instance),
                "sockets keep their gem order through the replaced catalog");
            Assert.That(ReadColor(_mainHand, "_GemColor1"), Is.EqualTo(GemColor(GemType.Fortitude)).Using(ColorEqualityComparer.Instance));
        }

        [Test]
        public void TheOverlay_NeverWritesTheSpriteRendererColor_OfItselfOrItsBase()
        {
            Equip(EquipmentSlot.Helmet, _helmet, PieceRecord(GemSocketPieceKind.Helmet, 1, ImbueElement.None));
            var fadedByVisibility = new Color(1f, 1f, 1f, 0.4f);
            _helmetRig.Overlay.color = fadedByVisibility;
            var tint = new Color(0.2f, 0.3f, 0.4f, 1f);
            _helmetRig.Base.color = tint;

            _presenter.PresentFrame();
            _presenter.PresentFrame();

            Assert.That(_helmetRig.Overlay.color, Is.EqualTo(fadedByVisibility), "EntityVisibilityPresenter owns the fade of this color");
            Assert.That(_helmetRig.Base.color, Is.EqualTo(tint));
        }

        [Test]
        public void TheBaseRenderer_KeepsItsMaterial()
        {
            Material original = _mainHand.Base.sharedMaterial;
            Equip(EquipmentSlot.WeaponSetAMainHand, _sword, WeaponRecord(WeaponScalingGrade.S, ImbueElement.Fire));
            _source.ActiveSet = WeaponSetSlot.SetA;

            _presenter.PresentFrame();

            Assert.That(_mainHand.Base.sharedMaterial, Is.SameAs(original), "hit flash swaps the base material and must keep working");
            var block = new MaterialPropertyBlock();
            _mainHand.Base.GetPropertyBlock(block);
            Assert.That(block.isEmpty, Is.True, "the base renderer carries no enhancement data");
        }

        [Test]
        public void UndecodableRecord_IsReportedOnce_AndShowsNothing()
        {
            Equip(EquipmentSlot.Helmet, _helmet, EquipmentUnitNetworkData.FromWords(1 << 15, 0));
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("reserved"));

            _presenter.PresentFrame();
            _source.Revision++;
            _presenter.PresentFrame();

            Assert.That(_helmetRig.Overlay.enabled, Is.False);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void ExecutionOrder_IsAfterTheWeaponAndArmorPresenters_ItMirrors()
        {
            int Order(Type type) => ((DefaultExecutionOrder)Attribute.GetCustomAttribute(type, typeof(DefaultExecutionOrder))).order;

            int own = Order(typeof(PlayerEquipmentEnhancementPresenter));

            Assert.That(own, Is.GreaterThan(Order(typeof(PlayerWeaponPresenter))));
            Assert.That(own, Is.GreaterThan(Order(typeof(PlayerArmorPresenter))), "the armor sprites are copied in its LateUpdate");
        }

        [UnityTest]
        public IEnumerator LateUpdate_DrivesThePresenterEveryFrame()
        {
            Equip(EquipmentSlot.Helmet, _helmet, PieceRecord(GemSocketPieceKind.Helmet, 2, ImbueElement.None));
            _source.Revision++;
            yield return null;
            _helmetRig.Base.sprite = _spriteB;
            yield return null;

            Assert.That(_helmetRig.Overlay.enabled, Is.True);
            Assert.That(_helmetRig.Overlay.sprite, Is.SameAs(_spriteB));
        }

        // ---- helpers ----------------------------------------------------------------------------------------------

        private static Color ReadColor(Rig rig, string property)
        {
            var block = new MaterialPropertyBlock();
            rig.Overlay.GetPropertyBlock(block);
            return block.GetColor(property);
        }

        private Color GemColor(GemType type)
        {
            Assert.That(_profile.TryGetGemColor(type, out Color color), Is.True);
            return color;
        }

        private void Equip(EquipmentSlot slot, LootDefinition definition, EquipmentUnitNetworkData record)
        {
            _source.Slots[slot] = (definition, record);
            if (_source.Revision == 0) _source.Revision = 1;
        }

        private WeaponGemSocket Gem(GemType type)
        {
            Assert.That(GemCatalogRules.TryGetEntry(type, GemSize.Fragment, out GemCatalogEntry entry), Is.True);
            Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId(entry.Id), out WeaponGemSocket socket, out string error), Is.True, error);
            return socket;
        }

        private EquipmentUnitNetworkData WeaponRecord(WeaponScalingGrade grade, ImbueElement imbue, params WeaponGemSocket[] sockets) =>
            WeaponRecordFor(_catalog, grade, imbue, sockets);

        private EquipmentUnitNetworkData WeaponRecordFor(LootDefinitionCatalog catalog, WeaponScalingGrade grade, ImbueElement imbue,
            params WeaponGemSocket[] sockets)
        {
            WeaponScalingModifier primary = default;
            if (grade != WeaponScalingGrade.None)
                Assert.That(WeaponScalingModifier.TryCreate(CharacterAttribute.Strength, grade, out primary, out string scalingError), Is.True, scalingError);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, sockets, out GemSocketSet set, out string error), Is.True, error);
            Assert.That(WeaponInstanceModifiers.TryCreate(primary, default, CharacterAttribute.Strength, set, new EquipmentImbue(imbue),
                out WeaponInstanceModifiers modifiers, out error), Is.True, error);
            Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(modifiers, CharacterAttribute.Strength, catalog,
                out EquipmentUnitNetworkData record, out error), Is.True, error);
            return record;
        }

        private EquipmentUnitNetworkData PieceRecord(GemSocketPieceKind kind, int level, ImbueElement imbue, params WeaponGemSocket[] sockets)
        {
            Assert.That(GemSocketSet.TryCreate(kind, sockets, out GemSocketSet set, out string error), Is.True, error);
            Assert.That(EquipmentUnitNetworkData.TryCreate(kind, set, level, new EquipmentImbue(imbue), _catalog,
                out EquipmentUnitNetworkData record, out error), Is.True, error);
            return record;
        }

        private LootDefinition Piece(string id, LootCategory category, bool withWeapon = false)
        {
            LootDefinition loot = Own(ScriptableObject.CreateInstance<LootDefinition>());
            SetField(loot, "_id", id);
            SetField(loot, "_displayName", id);
            SetField(loot, "_category", category);
            if (withWeapon) SetField(loot, "_weaponDefinition", Own(ScriptableObject.CreateInstance<WeaponDefinition>()));
            _definitions.Add(loot);
            return loot;
        }

        private T Own<T>(T created) where T : Object
        {
            _created.Add(created);
            return created;
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, PrivateInstance);
            Assert.That(field, Is.Not.Null, $"{target.GetType().Name}.{name}");
            field.SetValue(target, value);
        }

        private sealed class Rig
        {
            public readonly SpriteRenderer Base;
            public readonly SpriteRenderer Overlay;
            public readonly ParticleSystem Aura;
            public ParticleSystemRenderer AuraRenderer => Aura.GetComponent<ParticleSystemRenderer>();

            public Rig(GameObject root, string name, bool withAura)
            {
                var baseObject = new GameObject(name + "Base");
                baseObject.transform.SetParent(root.transform, false);
                Base = baseObject.AddComponent<SpriteRenderer>();
                var overlayObject = new GameObject(name + "Overlay");
                overlayObject.transform.SetParent(baseObject.transform, false);
                Overlay = overlayObject.AddComponent<SpriteRenderer>();
                Overlay.enabled = false;
                if (!withAura) return;
                var auraObject = new GameObject(name + "Aura");
                auraObject.transform.SetParent(baseObject.transform, false);
                Aura = auraObject.AddComponent<ParticleSystem>();
                ParticleSystem.MainModule main = Aura.main;
                main.playOnAwake = false;
                Aura.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            }
        }

        private sealed class FakeSource : IEquipmentEnhancementSource
        {
            public readonly Dictionary<EquipmentSlot, (LootDefinition Definition, EquipmentUnitNetworkData Record)> Slots = new();

            public bool IsReadable { get; set; } = true;
            public int Revision { get; set; }
            public WeaponSetSlot ActiveSet { get; set; } = WeaponSetSlot.None;
            public LootDefinitionCatalog LootCatalog { get; set; }

            public int ObservedEquipmentRevision => IsReadable ? Revision : 0;
            public WeaponSetSlot ActiveWeaponSetSlot => IsReadable ? ActiveSet : WeaponSetSlot.None;

            public bool TryGetSlotDefinition(EquipmentSlot slot, out LootDefinition definition)
            {
                bool found = IsReadable && Slots.TryGetValue(slot, out var entry);
                definition = found ? Slots[slot].Definition : null;
                return found;
            }

            public bool TryGetSlotRecord(EquipmentSlot slot, out EquipmentUnitNetworkData record)
            {
                record = IsReadable && Slots.TryGetValue(slot, out var entry) ? entry.Record : default;
                return EquipmentSlotRules.IsEquipmentSlot(slot);
            }
        }
    }
}
#endif
