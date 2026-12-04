#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

/// <summary>
/// Builds real loot, ability and mission catalogs from id lists, in the given serialized order,
/// so fingerprint tests go through each catalog's own cache and sort rules.
/// </summary>
internal sealed class ContentCatalogFixture : IDisposable
{
    private readonly List<Object> _owned = new();

    public LootDefinitionCatalog Loot { get; }
    public AbilityDefinitionCatalog Ability { get; }
    public MissionDefinitionCatalog Mission { get; }

    public ContentCatalogFixture(string[] lootIds, string[] abilityIds, string[] missionIds)
    {
        Loot = CreateCatalog<LootDefinitionCatalog, LootDefinition>(lootIds);
        Mission = CreateCatalog<MissionDefinitionCatalog, MissionDefinition>(missionIds);

        var abilities = new List<AbilityDefinition>();
        foreach (string id in abilityIds)
        {
            abilities.Add(Own(AbilityTestFactory.CreateDefinition(id)));
        }

        Ability = Own(AbilityTestFactory.CreateCatalog(abilities.ToArray()));
    }

    public string Fingerprint() => ContentFingerprint.Compute(Loot, Ability, Mission);

    public void Dispose()
    {
        foreach (Object owned in _owned)
        {
            if (owned != null)
            {
                Object.DestroyImmediate(owned);
            }
        }

        _owned.Clear();
    }

    private TCatalog CreateCatalog<TCatalog, TDefinition>(string[] ids)
        where TCatalog : ScriptableObject
        where TDefinition : ScriptableObject
    {
        var definitions = new List<TDefinition>();
        foreach (string id in ids)
        {
            if (id == null)
            {
                definitions.Add(null);
                continue;
            }

            var definition = Own(ScriptableObject.CreateInstance<TDefinition>());
            SetField(definition, "_id", id);
            definitions.Add(definition);
        }

        var catalog = Own(ScriptableObject.CreateInstance<TCatalog>());
        SetField(catalog, "_definitions", definitions);
        SetField(catalog, "_isCacheDirty", true);
        return catalog;
    }

    private T Own<T>(T instance) where T : Object
    {
        instance.hideFlags = HideFlags.HideAndDontSave;
        _owned.Add(instance);
        return instance;
    }

    private static void SetField(object target, string name, object value)
    {
        FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null, $"Field '{name}' was not found on {target.GetType().Name}.");
        field.SetValue(target, value);
    }
}

public sealed class ContentFingerprintTests
{
    private static readonly string[] Loot = { "RES_WITHERED_BONE", "CON_HEALTH_POTION", "WPN_SWORD" };
    private static readonly string[] Abilities = { "charge", "trap", "vital_drain" };
    private static readonly string[] Missions = { "mission_b", "mission_a" };

    private static string Compute(string[] loot, string[] abilities, string[] missions)
    {
        using var fixture = new ContentCatalogFixture(loot, abilities, missions);
        return fixture.Fingerprint();
    }

    [Test]
    public void Compute_SameContentInSeparateCatalogs_IsDeterministic()
    {
        string first = Compute(Loot, Abilities, Missions);
        string second = Compute(Loot, Abilities, Missions);

        Assert.That(second, Is.EqualTo(first));
    }

    [Test]
    public void Compute_HasShortLowercaseHexFormat()
    {
        string fingerprint = Compute(Loot, Abilities, Missions);

        Assert.That(fingerprint, Has.Length.EqualTo(ContentFingerprint.HexLength));
        Assert.That(ContentFingerprint.HexLength, Is.EqualTo(16));
        Assert.That(fingerprint, Does.Match("^[0-9a-f]{16}$"));
    }

    [Test]
    public void Compute_IgnoresSerializedOrderOfEveryCatalog()
    {
        string ordered = Compute(
            new[] { "A_LOOT", "B_LOOT", "C_LOOT" },
            new[] { "alpha", "beta", "gamma" },
            new[] { "m1", "m2", "m3" });
        string shuffled = Compute(
            new[] { "C_LOOT", "A_LOOT", "B_LOOT" },
            new[] { "gamma", "alpha", "beta" },
            new[] { "m3", "m1", "m2" });

        Assert.That(shuffled, Is.EqualTo(ordered));
    }

    [Test]
    public void Compute_UsesEachCatalogsFilteringOfDuplicatesAndInvalidEntries()
    {
        string clean = Compute(
            new[] { "A_LOOT", "B_LOOT" },
            new[] { "alpha", "beta" },
            new[] { "m1", "m2" });
        // Null entries, empty ids and repeated ids are skipped by each catalog's cache rebuild;
        // an invalid ability id (uppercase) is skipped by the ability cache.
        string noisy = Compute(
            new[] { "A_LOOT", null, "B_LOOT", "A_LOOT", string.Empty },
            new[] { "alpha", "Not Valid", "beta", "alpha", null },
            new[] { "m1", null, "m2", "m1", string.Empty });

        Assert.That(noisy, Is.EqualTo(clean));
    }

    [Test]
    public void Compute_ChangesWhenAnIdIsAddedRemovedOrRenamedInAnyCatalog()
    {
        string baseline = Compute(Loot, Abilities, Missions);
        var changes = new Dictionary<string, string>
        {
            ["loot added"] = Compute(Append(Loot, "NEW_LOOT"), Abilities, Missions),
            ["loot removed"] = Compute(Without(Loot, "WPN_SWORD"), Abilities, Missions),
            ["loot renamed"] = Compute(Replace(Loot, "WPN_SWORD", "WPN_SWORD2"), Abilities, Missions),
            ["ability added"] = Compute(Loot, Append(Abilities, "new_ability"), Missions),
            ["ability removed"] = Compute(Loot, Without(Abilities, "trap"), Missions),
            ["ability renamed"] = Compute(Loot, Replace(Abilities, "trap", "trap2"), Missions),
            ["mission added"] = Compute(Loot, Abilities, Append(Missions, "mission_c")),
            ["mission removed"] = Compute(Loot, Abilities, Without(Missions, "mission_a")),
            ["mission renamed"] = Compute(Loot, Abilities, Replace(Missions, "mission_a", "mission_a2")),
        };

        foreach (KeyValuePair<string, string> change in changes)
        {
            Assert.That(change.Value, Is.Not.EqualTo(baseline), change.Key);
        }

        Assert.That(new HashSet<string>(changes.Values).Count, Is.EqualTo(changes.Count),
            "Each distinct change must produce a distinct fingerprint.");
    }

    [Test]
    public void Compute_ChangesWhenAnIdMovesBetweenCatalogs()
    {
        string inLoot = Compute(new[] { "a1", "shared_id" }, new[] { "b1" }, new[] { "c1" });
        string inAbilities = Compute(new[] { "a1" }, new[] { "b1", "shared_id" }, new[] { "c1" });
        string inMissions = Compute(new[] { "a1" }, new[] { "b1" }, new[] { "c1", "shared_id" });

        Assert.That(new HashSet<string> { inLoot, inAbilities, inMissions }.Count, Is.EqualTo(3));
    }

    [Test]
    public void Compute_ListOverload_DistinguishesIdBoundaries()
    {
        string joined = ContentFingerprint.Compute(new[] { "ab" }, Array.Empty<string>(), Array.Empty<string>());
        string split = ContentFingerprint.Compute(new[] { "a", "b" }, Array.Empty<string>(), Array.Empty<string>());

        Assert.That(split, Is.Not.EqualTo(joined));
    }

    [Test]
    public void Compute_ListOverload_FollowsTheGivenIndexOrder()
    {
        string forward = ContentFingerprint.Compute(new[] { "a", "b" }, new[] { "x" }, new[] { "m" });
        string reversed = ContentFingerprint.Compute(new[] { "b", "a" }, new[] { "x" }, new[] { "m" });

        Assert.That(reversed, Is.Not.EqualTo(forward),
            "The fingerprint must capture the index-to-id mapping, so it hashes the catalog order as given.");
    }

    [Test]
    public void Compute_IsPinnedToTheDocumentedFraming()
    {
        // Independent recomputation of SHA-256 over the documented byte stream, truncated to 16 hex.
        Assert.That(
            ContentFingerprint.Compute(new[] { "a", "bc" }, new[] { "x" }, Array.Empty<string>()),
            Is.EqualTo(PinnedFingerprint));
    }

    // SHA-256 of "grimhold-content-fingerprint/v1\nloot:2\n1:a\n2:bc\nabilities:1\n1:x\nmissions:0\n".
    private const string PinnedFingerprint = "e256c2869d02d91a";

    [Test]
    public void Compute_IsCultureInvariant()
    {
        string[] loot = { "Ilk_item", "ilk_item", "İlk_item", "ılk_item", "WPN_I" };
        string[] missions = { "mission_i", "mission_I" };
        string invariant = Compute(loot, Abilities, missions);

        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        CultureInfo previousUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var turkish = new CultureInfo("tr-TR");
            CultureInfo.CurrentCulture = turkish;
            CultureInfo.CurrentUICulture = turkish;

            Assert.That(Compute(loot, Abilities, missions), Is.EqualTo(invariant));
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    [Test]
    public void Compute_RejectsMissingCatalogsAndNullIds()
    {
        using var fixture = new ContentCatalogFixture(Loot, Abilities, Missions);

        Assert.Throws<ArgumentNullException>(() => ContentFingerprint.Compute(null, fixture.Ability, fixture.Mission));
        Assert.Throws<ArgumentNullException>(() => ContentFingerprint.Compute(fixture.Loot, null, fixture.Mission));
        Assert.Throws<ArgumentNullException>(() => ContentFingerprint.Compute(fixture.Loot, fixture.Ability, null));
        Assert.Throws<ArgumentNullException>(() =>
            ContentFingerprint.Compute(null, Array.Empty<string>(), Array.Empty<string>()));
        Assert.Throws<ArgumentException>(() =>
            ContentFingerprint.Compute(new string[] { null }, Array.Empty<string>(), Array.Empty<string>()));
    }

    private static string[] Append(string[] ids, string id)
    {
        var result = new List<string>(ids) { id };
        return result.ToArray();
    }

    private static string[] Without(string[] ids, string id)
    {
        var result = new List<string>(ids);
        Assert.That(result.Remove(id), Is.True);
        return result.ToArray();
    }

    private static string[] Replace(string[] ids, string oldId, string newId)
    {
        var result = new List<string>(ids);
        int index = result.IndexOf(oldId);
        Assert.That(index, Is.GreaterThanOrEqualTo(0));
        result[index] = newId;
        return result.ToArray();
    }
}
#endif
