#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Presentation
{
    public sealed class LootPickupWorldSpriteTests
    {
        private Texture2D _texture;
        private Sprite _world;
        private Sprite _interactable;

        [SetUp]
        public void SetUp()
        {
            _texture = new Texture2D(4, 4);
            _world = Sprite.Create(_texture, new Rect(0, 0, 2, 2), Vector2.one * 0.5f);
            _interactable = Sprite.Create(_texture, new Rect(2, 2, 2, 2), Vector2.one * 0.5f);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_world);
            Object.DestroyImmediate(_interactable);
            Object.DestroyImmediate(_texture);
        }

        [Test]
        public void Selected_WithAVariant_ShowsTheInteractableSprite()
        {
            Assert.That(LootPickupWorldSprite.Resolve(_world, _interactable, true), Is.SameAs(_interactable));
        }

        [Test]
        public void Selected_WithoutAVariant_KeepsTheWorldSprite()
        {
            Assert.That(LootPickupWorldSprite.Resolve(_world, null, true), Is.SameAs(_world));
        }

        [Test]
        public void NotSelected_ShowsTheWorldSpriteEvenWithAVariant()
        {
            Assert.That(LootPickupWorldSprite.Resolve(_world, _interactable, false), Is.SameAs(_world));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void WithoutAWorldSprite_ReturnsNullLikeTheUnresolvedDefinition(bool selected)
        {
            Assert.That(LootPickupWorldSprite.Resolve(null, null, selected), Is.Null);
        }

        [Test]
        public void Selected_WithAVariantButNoWorldSprite_StillShowsTheVariant()
        {
            Assert.That(LootPickupWorldSprite.Resolve(null, _interactable, true), Is.SameAs(_interactable));
        }
    }
}
#endif
