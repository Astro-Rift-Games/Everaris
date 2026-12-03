using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

public sealed class SprintFeedbackPrefabCompositionTests
{
    private const string NetworkPlayerPath = "Assets/Prefabs/NetworkPlayer.prefab";
    private const string SocialPlayerPath = "Assets/Prefabs/SocialPlayer.prefab";

    [TestCase(NetworkPlayerPath)]
    [TestCase(SocialPlayerPath)]
    public void PlayerPrefab_WiresTheSprintFeedbackPresenterToTheVisualChildAndWorldSpaceDust(string path)
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        Assert.That(prefab, Is.Not.Null, path);

        var presenter = prefab.GetComponent<SprintFeedbackPresenter>();
        Assert.That(presenter, Is.Not.Null, "the presenter lives on the network root, which owns the rendered position");

        var serialized = new SerializedObject(presenter);
        var visualRoot = (Transform)serialized.FindProperty("_visualRoot").objectReferenceValue;
        var dust = (ParticleSystem)serialized.FindProperty("_dust").objectReferenceValue;
        Assert.That(visualRoot, Is.Not.Null);
        Assert.That(visualRoot.name, Is.EqualTo("VisualRoot"));
        Assert.That(visualRoot, Is.Not.EqualTo(prefab.transform), "squash and lean never write the network root");
        Assert.That(dust, Is.Not.Null);
        Assert.That(dust.transform.parent, Is.EqualTo(visualRoot), "dust follows the visual so elevation offsets carry it");

        ParticleSystem.MainModule main = dust.main;
        Assert.That(main.simulationSpace, Is.EqualTo(ParticleSystemSimulationSpace.World));
        Assert.That(main.scalingMode, Is.EqualTo(ParticleSystemScalingMode.Local), "the squash must not resize particles");
        Assert.That(main.playOnAwake, Is.False);
        Assert.That(main.loop, Is.False);
        Assert.That(dust.emission.enabled, Is.False, "bursts are emitted by script on sprint start only");

        var renderer = dust.GetComponent<ParticleSystemRenderer>();
        Assert.That(renderer.sharedMaterial, Is.Not.Null);
        Assert.That(renderer.sortingLayerName, Is.EqualTo("Characters"));
        Assert.That(renderer.sortingOrder, Is.LessThan(0), "the puff sits behind the legs");
    }

    [Test]
    public void NetworkPlayer_RegistersTheDustRendererWithEntityVisibilityToAvoidLeakingPositionThroughFog()
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(NetworkPlayerPath);
        var presenter = prefab.GetComponent<SprintFeedbackPresenter>();
        var dust = (ParticleSystem)new SerializedObject(presenter).FindProperty("_dust").objectReferenceValue;
        MonoBehaviour visibility = prefab.GetComponents<MonoBehaviour>()
            .FirstOrDefault(component => component != null && component.GetType().Name == "EntityVisibilityPresenter");
        Assert.That(visibility, Is.Not.Null);

        SerializedProperty renderers = new SerializedObject(visibility).FindProperty("_renderers");
        var registered = Enumerable.Range(0, renderers.arraySize)
            .Select(i => renderers.GetArrayElementAtIndex(i).objectReferenceValue)
            .ToArray();

        Assert.That(registered, Does.Contain(dust.GetComponent<ParticleSystemRenderer>()));
    }
}
