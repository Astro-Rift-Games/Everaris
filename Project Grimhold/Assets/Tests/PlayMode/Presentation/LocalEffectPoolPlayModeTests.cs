#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Presentation
{
    /// <summary>TASK-414: local impact effects and stuck projectiles reuse their objects and leave nothing behind.</summary>
    public sealed class LocalEffectPoolPlayModeTests
    {
        private const string EffectName = "PoolTestEffect";
        private readonly List<Object> _owned = new();
        private Scene _previousScene;
        private Scene _scene;
        private ParticleSystem _prefab;
        private SpriteRenderer _arrow;

        [SetUp]
        public void SetUp()
        {
            _previousScene = SceneManager.GetActiveScene();
            var holder = Own(new GameObject("PoolTestSources"));
            holder.SetActive(false);
            _prefab = NewEffect(holder.transform);
            var texture = Own(new Texture2D(4, 10));
            _arrow = new GameObject("Arrow").AddComponent<SpriteRenderer>();
            _arrow.transform.SetParent(holder.transform, false);
            _arrow.sprite = Own(Sprite.Create(texture, new Rect(0, 0, 4, 10), Vector2.one * .5f, 10f));
            // The effects live in the active scene, as in a Raid.
            _scene = SceneManager.CreateScene("PoolTestRaid");
            SceneManager.SetActiveScene(_scene);
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_scene.isLoaded) yield return LeaveScene();
            foreach (Object item in _owned) if (item != null) Object.Destroy(item);
            _owned.Clear();
            yield return null;
        }

        [UnityTest]
        public IEnumerator RepeatedBursts_AfterWarmUp_CreateNothing()
        {
            yield return Burst();
            HashSet<int> effects = Ids(Effects()), arrows = Ids(Arrows()), sprites = Ids(CutSprites());
            Assert.That((effects.Count, arrows.Count, sprites.Count), Is.EqualTo((8, 8, 1)));
            for (int repetition = 0; repetition < 3; repetition++)
            {
                yield return Burst();
                Assert.That(Ids(Effects()), Is.EquivalentTo(effects));
                Assert.That(Ids(Arrows()), Is.EquivalentTo(arrows));
                Assert.That(Ids(CutSprites()), Is.EquivalentTo(sprites));
            }

            Assert.That(Effects().Any(effect => effect.gameObject.activeSelf) || Arrows().Any(arrow => arrow.gameObject.activeSelf), Is.False);
        }

        [UnityTest]
        public IEnumerator ReusedEffect_ShowsItsAuthoredLookAgain()
        {
            ParticleEffectPlayer.Play(_prefab, new Vector2(1f, 1f), Quaternion.Euler(0f, 0f, 90f), Color.magenta, oneShot: true);
            ParticleSystem effect = Effects().Single();
            Assert.That(effect.main.startColor.color, Is.EqualTo(Color.magenta));
            yield return UntilIdle();

            ParticleEffectPlayer.Play(_prefab, new Vector2(5f, 6f));
            Assert.That(Effects().Single(), Is.SameAs(effect));
            Assert.That(effect.main.startColor.color, Is.EqualTo(Color.green));
            Assert.That(effect.main.loop, Is.EqualTo(_prefab.main.loop));
            Assert.That((Vector2)effect.transform.position, Is.EqualTo(new Vector2(5f, 6f)));
            Assert.That(effect.transform.rotation, Is.EqualTo(Quaternion.identity));
            Assert.That(effect.isPlaying, Is.True);
            int most = 0;
            while (effect.gameObject.activeSelf)
            {
                most = Mathf.Max(most, effect.particleCount);
                yield return null;
            }

            Assert.That(most, Is.EqualTo(1), "It must emit again, without particles of the previous use.");
        }

        [UnityTest]
        public IEnumerator ReusedEffectLight_StartsDark()
        {
            // The magic impacts light their surroundings and can end before that light faded out.
            var lightObject = new GameObject("Light");
            lightObject.transform.SetParent(_prefab.transform, false);
            var authored = lightObject.AddComponent<UnityEngine.Rendering.Universal.Light2D>();
            lightObject.AddComponent<ParticleDrivenLight2D>().Configure(authored, _prefab, 0f, 100f);
            authored.intensity = 2f;

            ParticleSystem effect = ParticleEffectPlayer.Play(_prefab, Vector2.zero, oneShot: true).GetComponent<ParticleSystem>();
            var light = effect.GetComponentInChildren<UnityEngine.Rendering.Universal.Light2D>(true);
            effect.GetComponentInChildren<ParticleDrivenLight2D>(true).Advance(1f);
            Assert.That(light.intensity, Is.GreaterThan(0f));
            yield return UntilIdle();

            Assert.That(ParticleEffectPlayer.Play(_prefab, Vector2.zero, oneShot: true), Is.SameAs(effect.gameObject));
            Assert.That(light.intensity, Is.Zero, "Light of the previous use.");
            Assert.That(light.enabled, Is.False);
        }

        [UnityTest]
        public IEnumerator ReusedStuckProjectile_ForgetsItsPreviousBody()
        {
            var body = Own(new GameObject("Body", typeof(BoxCollider2D)));
            StuckProjectileVisual first = Stick(Vector2.zero, body.transform, body.GetComponent<Collider2D>(), 5f);
            Object.Destroy(body);
            yield return null;
            yield return null;
            Assert.That(first != null && !first.gameObject.activeSelf, Is.True, "A lost body must return the visual to the pool.");

            StuckProjectileVisual second = Stick(new Vector2(3f, 4f), null, null, 5f);
            Assert.That(second, Is.SameAs(first));
            yield return null;
            yield return null;
            Assert.That(second.gameObject.activeSelf && !second.IsExpired, Is.True, "It expired with the body of its previous use.");
            Assert.That((Vector2)second.transform.position, Is.EqualTo(new Vector2(3f, 4f)));
            Assert.That(second.GetComponent<SpriteRenderer>().color.a, Is.EqualTo(1f));
        }

        [UnityTest]
        public IEnumerator Pool_IsBounded_AndRecyclesTheOldest()
        {
            var first = ParticleEffectPlayer.Play(_prefab, new Vector2(-9f, 0f));
            for (int index = 0; index < LocalEffectPool.MaxEffectsPerPrefab; index++) ParticleEffectPlayer.Play(_prefab, new Vector2(index, 0f));
            Assert.That(Effects(), Has.Length.EqualTo(LocalEffectPool.MaxEffectsPerPrefab));
            Assert.That(first.transform.position.x, Is.EqualTo(LocalEffectPool.MaxEffectsPerPrefab - 1f));
            for (int index = 0; index <= LocalEffectPool.MaxStuckProjectiles; index++) Stick(new Vector2(index, 0f), null, null, 5f);
            Assert.That(Arrows(), Has.Length.EqualTo(LocalEffectPool.MaxStuckProjectiles));
            yield return null;
        }

        [UnityTest]
        public IEnumerator LeavingTheScene_ReleasesEverything_AndTheNextSceneWorks()
        {
            yield return Burst();
            ParticleEffectPlayer.Play(_prefab, Vector2.zero);
            Stick(Vector2.zero, null, null, 5f);
            yield return LeaveScene();
            yield return null;
            Assert.That(Effects(), Is.Empty);
            Assert.That(Arrows(), Is.Empty);
            Assert.That(CutSprites(), Is.Empty);

            _scene = SceneManager.CreateScene("PoolTestTown");
            SceneManager.SetActiveScene(_scene);
            Assert.That(ParticleEffectPlayer.Play(_prefab, Vector2.zero).scene, Is.EqualTo(_scene));
            Assert.That(Stick(Vector2.zero, null, null, 5f).GetComponent<SpriteRenderer>().sprite, Is.Not.Null);
        }

        private IEnumerator Burst()
        {
            for (int index = 0; index < 8; index++)
            {
                ParticleEffectPlayer.Play(_prefab, new Vector2(index, 0f), oneShot: true);
                Stick(new Vector2(index, 1f), null, null, 0.05f);
            }

            yield return UntilIdle();
        }

        private IEnumerator UntilIdle()
        {
            float deadline = Time.realtimeSinceStartup + 5f;
            while (Time.realtimeSinceStartup < deadline && (Effects().Any(effect => effect.gameObject.activeSelf) || Arrows().Any(arrow => arrow.gameObject.activeSelf)))
                yield return null;
            yield return null;
        }

        private IEnumerator LeaveScene()
        {
            SceneManager.SetActiveScene(_previousScene);
            yield return SceneManager.UnloadSceneAsync(_scene);
        }

        private StuckProjectileVisual Stick(Vector2 position, Transform target, Collider2D anchor, float hold) =>
            StuckProjectileVisual.Create(_arrow, position, Vector2.up, 0.5f, target, hold, 0f, 0, anchor);

        private static ParticleSystem[] Effects() => Object.FindObjectsByType<ParticleSystem>(FindObjectsInactive.Include)
            .Where(effect => effect.name == EffectName + "(Clone)").ToArray();

        private static StuckProjectileVisual[] Arrows() => Object.FindObjectsByType<StuckProjectileVisual>(FindObjectsInactive.Include);

        private static Sprite[] CutSprites() => Resources.FindObjectsOfTypeAll<Sprite>().Where(sprite => sprite.name.EndsWith("(stuck)")).ToArray();

        private static HashSet<int> Ids(IEnumerable<Object> items) => items.Select(item => item.GetHashCode()).ToHashSet();

        private T Own<T>(T item) where T : Object
        {
            _owned.Add(item);
            return item;
        }

        private static ParticleSystem NewEffect(Transform parent)
        {
            var effect = new GameObject(EffectName).AddComponent<ParticleSystem>();
            effect.transform.SetParent(parent, false);
            effect.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            ParticleSystem.MainModule main = effect.main;
            main.duration = 0.05f;
            main.startLifetime = 0.2f;
            main.startColor = Color.green;
            main.loop = false;
            main.stopAction = ParticleSystemStopAction.Destroy;
            ParticleSystem.EmissionModule emission = effect.emission;
            emission.rateOverTime = 0f;
            emission.SetBursts(new[] { new ParticleSystem.Burst(0f, 1) });
            return effect;
        }
    }
}
#endif
