#if UNITY_INCLUDE_TESTS
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Equipment
{
    /// <summary>Builds configured gem ScriptableObjects through the serialized fields, as an asset would hold them.</summary>
    internal static class GemTestFactory
    {
        /// <summary>The caller owns (and destroys) the returned object.</summary>
        public static GemDefinition CreateDefinition(GemType type, GemSize size)
        {
            GemDefinition gem = ScriptableObject.CreateInstance<GemDefinition>();
            SetField(gem, "_type", type);
            SetField(gem, "_size", size);
            return gem;
        }

        /// <summary>A gem loot of the given type and size whose id follows the catalog contract.</summary>
        public static LootDefinition CreateLoot(GemType type, GemSize size, out GemDefinition gem)
        {
            Assert.That(GemCatalogRules.TryGetEntry(type, size, out GemCatalogEntry entry), Is.True);
            gem = CreateDefinition(type, size);
            return CreateLoot(entry.Id, entry.DisplayName, gem);
        }

        public static LootDefinition CreateLoot(string id, string displayName, GemDefinition gem)
        {
            LootDefinition loot = ScriptableObject.CreateInstance<LootDefinition>();
            SetField(loot, "_id", id);
            SetField(loot, "_displayName", displayName);
            SetField(loot, "_category", LootCategory.Resource);
            SetField(loot, "_gemDefinition", gem);
            return loot;
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"Field {target.GetType().Name}.{name} was not found.");
            field.SetValue(target, value);
        }
    }
}
#endif
