#if UNITY_INCLUDE_TESTS
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Equipment
{
    public sealed class GemDefinitionTests
    {
        private GemDefinition _gem;

        [SetUp]
        public void SetUp() => _gem = ScriptableObject.CreateInstance<GemDefinition>();

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_gem);

        [Test]
        public void NewAsset_IsInvalidUntilTypeAndSizeAreAssigned()
        {
            Assert.That(_gem.Type, Is.EqualTo(GemType.None));
            Assert.That(_gem.Size, Is.EqualTo(GemSize.None));
            Assert.That(_gem.TryValidate(out string error), Is.False);
            Assert.That(error, Is.Not.Null.And.Not.Empty);
        }

        [TestCase(GemType.Swiftness, GemSize.Fragment, GemFamily.Conventional, true)]
        [TestCase(GemType.Focus, GemSize.Perfect, GemFamily.Conventional, true)]
        [TestCase(GemType.Fire, GemSize.Gem, GemFamily.Elemental, false)]
        [TestCase(GemType.Toxic, GemSize.Gem, GemFamily.Elemental, false)]
        [TestCase(GemType.Stability, GemSize.Gem, GemFamily.Special, true)]
        [TestCase(GemType.Recovery, GemSize.Gem, GemFamily.Special, true)]
        public void ValidGem_DerivesFamilyAndSocketableFromType(GemType type, GemSize size, GemFamily family, bool socketable)
        {
            Set(type, size);

            Assert.That(_gem.TryValidate(out string error), Is.True, error);
            Assert.That(_gem.Family, Is.EqualTo(family));
            Assert.That(_gem.IsSocketable, Is.EqualTo(socketable));
        }

        [TestCase(GemType.Stability, GemSize.Fragment)]
        [TestCase(GemType.Healing, GemSize.Shard)]
        [TestCase(GemType.Recovery, GemSize.Perfect)]
        [TestCase(GemType.Fire, GemSize.Fragment)]
        [TestCase(GemType.Ice, GemSize.Shard)]
        [TestCase(GemType.Toxic, GemSize.Perfect)]
        public void SingleSizeFamilies_WithAnySizeButGem_FailValidation(GemType type, GemSize size)
        {
            Set(type, size);

            Assert.That(_gem.TryValidate(out string error), Is.False);
            Assert.That(error, Does.Contain(type.ToString()));
        }

        [TestCase(GemType.None, GemSize.Gem)]
        [TestCase(GemType.Fire, GemSize.None)]
        [TestCase((GemType)99, GemSize.Gem)]
        [TestCase(GemType.Fire, (GemSize)99)]
        public void UndefinedTypeOrSize_FailsValidation(GemType type, GemSize size)
        {
            Set(type, size);

            Assert.That(_gem.TryValidate(out string error), Is.False);
            Assert.That(error, Is.Not.Null.And.Not.Empty);
        }

        private void Set(GemType type, GemSize size)
        {
            SetField("_type", type);
            SetField("_size", size);
        }

        private void SetField(string name, object value)
        {
            FieldInfo field = typeof(GemDefinition).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, name);
            field.SetValue(_gem, value);
        }
    }
}
#endif
