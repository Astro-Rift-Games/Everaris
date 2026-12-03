using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

// Audio animation events are authored by hand on the generated clips. Regenerating a clip rebuilds its curves from
// the source, so it must leave the events already on the destination alone.
public sealed class DirectionalAnimationEventPreservationTests
{
    private const string SwingMain = "Audio_SwingMain";
    private const string SwingOff = "Audio_SwingOff";
    private const float EventTime = 0.25f;
    private string _root;

    [SetUp]
    public void SetUp() => _root = GeneratedAnimationTestSandbox.Create();

    [TearDown]
    public void TearDown() => GeneratedAnimationTestSandbox.Delete(_root);

    [TestCase("ArmingSword")]
    [TestCase("Rapier")]
    public void MainHandBake_KeepsTheEventsAlreadyOnTheDestinationClip(string weapon)
    {
        AnimationClip source = AssetDatabase.LoadAssetAtPath<AnimationClip>($"Assets/Animations/Weapons/{weapon}_Attack.anim");
        Assert.That(source, Is.Not.Null);
        Assert.That(HasEvent(source, SwingMain, EventTime), Is.False, "The source must not already carry the authored event.");
        string path = $"{_root}/{weapon}_Attack_S.anim";

        DirectionalAnimationGenerator.Bake(source, "S", path, weapon);
        AuthorEvent(path, SwingMain);
        DirectionalAnimationGenerator.Bake(source, "S", path, weapon);

        AnimationEvent[] events = AnimationUtility.GetAnimationEvents(AssetDatabase.LoadAssetAtPath<AnimationClip>(path));
        Assert.That(events, Has.Length.EqualTo(1), "Regeneration replaced the destination's events.");
        Assert.That(events[0].functionName, Is.EqualTo(SwingMain));
        Assert.That(events[0].time, Is.EqualTo(EventTime).Within(0.00001f));
    }

    [TestCase("ArmingSword")]
    [TestCase("MagicSword")]
    public void OffHandGeneration_KeepsTheEventsAlreadyOnTheDestinationClip(string lootName)
    {
        WeaponDefinition weapon = GeneratedAnimationTestSandbox.CopyWeapon(lootName, _root);

        OffHandAnimationGenerator.Generate(weapon);
        string path = AssetDatabase.GetAssetPath(weapon.Presentation.GetOffHandAttackClip(3));
        Assert.That(path, Does.StartWith(_root + "/"), "The off-hand clip must be written inside the sandbox.");
        AuthorEvent(path, SwingOff);
        OffHandAnimationGenerator.Generate(weapon);

        AnimationEvent[] events = AnimationUtility.GetAnimationEvents(AssetDatabase.LoadAssetAtPath<AnimationClip>(path));
        Assert.That(events, Has.Length.EqualTo(1), "Regeneration replaced the destination's events.");
        Assert.That(events[0].functionName, Is.EqualTo(SwingOff));
        Assert.That(events[0].time, Is.EqualTo(EventTime).Within(0.00001f));
    }

    [Test]
    public void FirstBake_TakesTheSourceEvents()
    {
        AnimationClip source = Object.Instantiate(
            AssetDatabase.LoadAssetAtPath<AnimationClip>("Assets/Animations/Weapons/Rapier_Attack.anim"));
        try
        {
            AnimationUtility.SetAnimationEvents(source, new[]
            {
                new AnimationEvent { functionName = SwingMain, time = EventTime }
            });
            string path = $"{_root}/Rapier_Attack_S.anim";
            Assert.That(AssetDatabase.LoadAssetAtPath<AnimationClip>(path), Is.Null);

            DirectionalAnimationGenerator.Bake(source, "S", path, "Rapier");

            AnimationEvent[] events = AnimationUtility.GetAnimationEvents(AssetDatabase.LoadAssetAtPath<AnimationClip>(path));
            Assert.That(events, Has.Length.EqualTo(1));
            Assert.That(events[0].functionName, Is.EqualTo(SwingMain));
            Assert.That(events[0].time, Is.EqualTo(EventTime).Within(0.00001f));
        }
        finally { Object.DestroyImmediate(source); }
    }

    // Replaces the clip's events with one and saves it, as an author does in the Animation window.
    private static void AuthorEvent(string path, string functionName)
    {
        AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        AnimationUtility.SetAnimationEvents(clip, new[] { new AnimationEvent { functionName = functionName, time = EventTime } });
        EditorUtility.SetDirty(clip);
        AssetDatabase.SaveAssetIfDirty(clip);
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        Assert.That(HasEvent(AssetDatabase.LoadAssetAtPath<AnimationClip>(path), functionName, EventTime), Is.True,
            "The authored event must be saved before regenerating.");
    }

    private static bool HasEvent(AnimationClip clip, string functionName, float time) =>
        AnimationUtility.GetAnimationEvents(clip).Any(e => e.functionName == functionName && Mathf.Approximately(e.time, time));
}
