using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

public sealed class ExhaustionFeedbackPrefabCompositionTests
{
    private const string NetworkPlayerPath = "Assets/Prefabs/NetworkPlayer.prefab";
    private const string SocialPlayerPath = "Assets/Prefabs/SocialPlayer.prefab";
    private const string SpriteUnlitDefaultGuid = "9dfc825aed78fcd4ba02077103263b40";

    private static ExhaustionFeedbackPresenter LoadPresenter(out GameObject prefab)
    {
        prefab = AssetDatabase.LoadAssetAtPath<GameObject>(NetworkPlayerPath);
        Assert.That(prefab, Is.Not.Null, NetworkPlayerPath);
        var presenter = prefab.GetComponent<ExhaustionFeedbackPresenter>();
        Assert.That(presenter, Is.Not.Null, "the presenter lives on the network root, which owns the replicated state");
        return presenter;
    }

    [Test]
    public void NetworkPlayer_WiresThePresenterToAnInactiveOverlayUnderTheVisualRoot()
    {
        ExhaustionFeedbackPresenter presenter = LoadPresenter(out GameObject prefab);
        var serialized = new SerializedObject(presenter);
        var overlay = (GameObject)serialized.FindProperty("_overlay").objectReferenceValue;
        var particles = (ParticleSystem)serialized.FindProperty("_particles").objectReferenceValue;

        Assert.That(overlay, Is.Not.Null);
        Assert.That(overlay, Is.Not.EqualTo(prefab), "the network root is never toggled");
        Assert.That(overlay.transform.parent.name, Is.EqualTo("VisualRoot"), "the overlay follows the visual so elevation offsets carry it");
        Assert.That(overlay.activeSelf, Is.False, "hidden until exhaustion is observed");
        Assert.That(overlay.transform.localPosition.y, Is.GreaterThan(0.6f), "the puffs start above the head (the sprite spans about +-0.69)");
        Assert.That(particles, Is.Not.Null);
        Assert.That(particles.gameObject, Is.EqualTo(overlay));
        Assert.That(serialized.FindProperty("_fadeOutSeconds").floatValue, Is.EqualTo(0.3f).Within(0.0001f));
    }

    [Test]
    public void NetworkPlayer_BreathPuffsAreLoopingSlowLowAlphaAndRiseWithThePlayer()
    {
        var particles = (ParticleSystem)new SerializedObject(LoadPresenter(out _)).FindProperty("_particles").objectReferenceValue;

        ParticleSystem.MainModule main = particles.main;
        Assert.That(main.loop, Is.True);
        Assert.That(main.playOnAwake, Is.False, "the presenter starts it, never the prefab");
        Assert.That(main.simulationSpace, Is.EqualTo(ParticleSystemSimulationSpace.Local), "puffs stay above a walking player's head");
        Assert.That(main.scalingMode, Is.EqualTo(ParticleSystemScalingMode.Local), "the visual-root squash must not resize particles");
        float rate = particles.emission.rateOverTime.constant;
        Assert.That(1f / rate, Is.InRange(0.5f, 0.7f), "roughly one puff every 0.5-0.7 s");
        Assert.That(main.startColor.colorMax.a, Is.LessThanOrEqualTo(0.5f), "low alpha");
        Assert.That(main.startColor.colorMin.a, Is.LessThanOrEqualTo(0.5f), "low alpha");
        Assert.That(particles.velocityOverLifetime.enabled && particles.velocityOverLifetime.y.constantMin > 0f, Is.True, "puffs rise");
    }

    [Test]
    public void NetworkPlayer_BreathRendererUsesTheSharedDustMaterialAndSortsAboveTheWholeCharacterRig()
    {
        var particles = (ParticleSystem)new SerializedObject(LoadPresenter(out GameObject prefab)).FindProperty("_particles").objectReferenceValue;
        var renderer = particles.GetComponent<ParticleSystemRenderer>();

        Assert.That(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(renderer.sharedMaterial)), Is.EqualTo(SpriteUnlitDefaultGuid));
        Assert.That(renderer.sortingLayerName, Is.EqualTo("Characters"));
        int highestOther = prefab.GetComponentsInChildren<Renderer>(true)
            .Where(other => other != renderer && other.sortingLayerName == "Characters")
            .Max(other => other.sortingOrder);
        Assert.That(renderer.sortingOrder, Is.GreaterThan(highestOther), "just above the character, weapon and hands included");
    }

    [Test]
    public void NetworkPlayer_RegistersTheBreathRendererWithEntityVisibilityToAvoidLeakingAHiddenPlayerThroughFog()
    {
        var particles = (ParticleSystem)new SerializedObject(LoadPresenter(out GameObject prefab)).FindProperty("_particles").objectReferenceValue;
        MonoBehaviour visibility = prefab.GetComponents<MonoBehaviour>()
            .FirstOrDefault(component => component != null && component.GetType().Name == "EntityVisibilityPresenter");
        Assert.That(visibility, Is.Not.Null);

        SerializedProperty renderers = new SerializedObject(visibility).FindProperty("_renderers");
        var registered = Enumerable.Range(0, renderers.arraySize)
            .Select(i => renderers.GetArrayElementAtIndex(i).objectReferenceValue)
            .ToArray();

        Assert.That(registered, Does.Contain(particles.GetComponent<ParticleSystemRenderer>()));
    }

    [Test]
    public void SocialPlayer_HasNoExhaustionFeedback_BecauseTownHasNoStamina()
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(SocialPlayerPath);
        Assert.That(prefab, Is.Not.Null, SocialPlayerPath);

        Assert.That(prefab.GetComponentInChildren<ExhaustionFeedbackPresenter>(true), Is.Null);
    }
}
