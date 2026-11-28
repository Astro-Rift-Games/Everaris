using NUnit.Framework;
using UnityEditor;
using UnityEngine;

/// <summary>TASK-337 (Docs 20 §5-§6 and 11 §14.2): explicit rift compatibility of abilities.</summary>
public sealed class AbilityCollapseRiftActivationTests
{
    private const string CatalogPath =
        "Assets/Scriptable Objects/Abilities/Catalogs/AbilityDefinitionCatalog.asset";

    private AbilityDefinition _definition;

    [TearDown]
    public void TearDown()
    {
        if (_definition != null) Object.DestroyImmediate(_definition);
    }

    [Test]
    public void NewDefinition_IsNotRiftCompatibleByDefault()
    {
        _definition = AbilityTestFactory.CreateDefinition("seismic_strike");

        Assert.That(_definition.ActivatesCollapseRifts, Is.False);
    }

    [Test]
    public void MvpCatalog_OnlySeismicStrikeIsRiftCompatible()
    {
        AbilityDefinitionCatalog catalog = AssetDatabase.LoadAssetAtPath<AbilityDefinitionCatalog>(CatalogPath);
        Assert.That(catalog, Is.Not.Null);

        foreach (AbilityDefinition definition in catalog.Definitions)
        {
            Assert.That(definition.ActivatesCollapseRifts, Is.EqualTo(definition.Id == "seismic_strike"), definition.Id);
        }
    }

    [Test]
    public void CompatibleAbility_ActivatesTheRiftsWithinItsOwnReachOnce()
    {
        _definition = CreateDefinition(activatesCollapseRifts: true);
        var sink = new RecordingRiftSink { Result = 2 };

        int activated = AbilityCollapseRiftActivation.TryActivate(_definition, sink, new Vector2(4f, -1f), 3f);

        Assert.That(activated, Is.EqualTo(2));
        Assert.That(sink.Calls, Is.EqualTo(1));
        Assert.That(sink.Center, Is.EqualTo(new Vector2(4f, -1f)));
        Assert.That(sink.Radius, Is.EqualTo(3f));
    }

    [Test]
    public void AbilityWithoutTheProperty_NeverActivatesRifts()
    {
        _definition = CreateDefinition(activatesCollapseRifts: false);
        var sink = new RecordingRiftSink { Result = 2 };

        int activated = AbilityCollapseRiftActivation.TryActivate(_definition, sink, Vector2.zero, 3f);

        Assert.That(activated, Is.Zero);
        Assert.That(sink.Calls, Is.Zero);
    }

    [Test]
    public void CompatibleAbility_WithoutACollapseDirector_ActivatesNothing()
    {
        _definition = CreateDefinition(activatesCollapseRifts: true);

        Assert.That(AbilityCollapseRiftActivation.TryActivate(_definition, null, Vector2.zero, 3f), Is.Zero);
    }

    [Test]
    public void MissingDefinition_NeverActivatesRifts()
    {
        var sink = new RecordingRiftSink { Result = 2 };

        Assert.That(AbilityCollapseRiftActivation.TryActivate(null, sink, Vector2.zero, 3f), Is.Zero);
        Assert.That(sink.Calls, Is.Zero);
    }

    private static AbilityDefinition CreateDefinition(bool activatesCollapseRifts)
    {
        AbilityDefinition definition = AbilityTestFactory.CreateDefinition("seismic_strike");
        var serialized = new SerializedObject(definition);
        serialized.FindProperty("_activatesCollapseRifts").boolValue = activatesCollapseRifts;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        return definition;
    }

    private sealed class RecordingRiftSink : ICollapseRiftActivationSink
    {
        public int Result;
        public int Calls;
        public Vector2 Center;
        public float Radius;

        public int TryActivateRiftsInRadius(Vector2 center, float radius)
        {
            Calls++;
            Center = center;
            Radius = radius;
            return Result;
        }
    }
}
