#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections;
using Fusion;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.Specter;
using Tests.PlayMode.Audio;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;

namespace Tests.PlayMode.Enemies
{
    /// <summary>
    /// TASK-361: the real Specter prefab in a real Fusion runner plays the delivered animation of each replicated
    /// state in the replicated facing, and leaves the renderer color alone so HitFlash keeps working.
    /// </summary>
    public sealed class SpecterVisualPresenterPlayModeTests
    {
        private const string SpecterPrefabGuid = "35da693761f9d7244bac33c1559a3918";

        private readonly AudioRunnerFixture _fixture = new();
        private SpecterStateSimulationDriver _driver;
        private SpecterAIController _specter;
        private Animator _animator;
        private SpriteRenderer _body;
        private EnemyFatalDamageSimulationDriver _damage;
        private Animator _scatter;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            yield return _fixture.Shutdown();
        }

        [UnityTest]
        public IEnumerator Spawn_PlaysIdleFacingSouth_WithAnUntintedBody()
        {
            yield return Begin();

            AssertPlaying("Idle_S");
            Assert.That(_body.enabled, Is.True);
            Assert.That(_body.color, Is.EqualTo(Color.white), "The animation, not a tint, reads incorporeal vs manifested.");
        }

        [UnityTest]
        public IEnumerator EachReplicatedState_PlaysItsAnimationInTheReplicatedFacing()
        {
            yield return Begin();

            yield return MoveTo(SpecterStateType.Persecucion, Vector2.right);
            AssertPlaying("Chase_SE");
            yield return MoveTo(SpecterStateType.Canalizacion, Vector2.up);
            AssertPlaying("Canalization_N");
            yield return MoveTo(SpecterStateType.Detonacion, Vector2.up);
            AssertPlaying("Detonation_N");
            yield return MoveTo(SpecterStateType.Recuperacion, new Vector2(-1f, 1f));
            AssertPlaying("Recovery_NW");
            yield return MoveTo(SpecterStateType.Desvanecimiento, new Vector2(-1f, -1f));
            AssertPlaying("Disappearance_SW");
            yield return MoveTo(SpecterStateType.Reaparicion, Vector2.down);
            AssertPlaying("Reappearance_S");
            yield return MoveTo(SpecterStateType.Reposo, new Vector2(1f, 1f));
            AssertPlaying("Idle_NE");
            Assert.That(_body.color, Is.EqualTo(Color.white), "No state writes a tint over HitFlash.");
        }

        [UnityTest]
        public IEnumerator Desvanecido_HidesTheBody_AndReaparicionShowsItAgain()
        {
            yield return Begin();

            yield return MoveTo(SpecterStateType.Desvanecido, Vector2.down);
            Assert.That(_body.enabled, Is.False);

            yield return MoveTo(SpecterStateType.Reaparicion, Vector2.down);
            Assert.That(_body.enabled, Is.True);
            AssertPlaying("Reappearance_S");
        }

        [UnityTest]
        public IEnumerator Canalizacion_SettlesIntoItsLoopAfterTheIntro()
        {
            yield return Begin();

            yield return MoveTo(SpecterStateType.Canalizacion, Vector2.down);
            yield return new WaitForSeconds(0.8f);

            AssertPlaying("CanalizationLoop_S");
        }

        [UnityTest]
        public IEnumerator Muerte_PlaysTheSingleDeathAnimation()
        {
            yield return Begin();

            yield return MoveTo(SpecterStateType.Muerte, Vector2.left);

            AssertPlaying("Death");
            Assert.That(_body.enabled, Is.True, "The collapsed body stays as the loot carrier.");
        }

        [UnityTest]
        public IEnumerator PhysicalHitOnTheIncorporealSpecter_ScattersWithoutDamage()
        {
            yield return Begin();
            float health = Health();

            yield return Hit(DamageType.Physical);

            Assert.That(_damage.LastResult.AppliedDamage, Is.EqualTo(0f));
            Assert.That(Health(), Is.EqualTo(health));
            Assert.That(_specter.AbsorbedPhysicalHitCount, Is.EqualTo(1));
            Assert.That(_scatter.GetCurrentAnimatorStateInfo(0).IsName(SpecterScatterObserver.ScatterStateName), Is.True);
            AssertPlaying("Idle_S");
        }

        [UnityTest]
        public IEnumerator MagicalHitOnTheIncorporealSpecter_DoesNotScatter()
        {
            yield return Begin();

            yield return Hit(DamageType.Magical);

            Assert.That(_damage.LastResult.AppliedDamage, Is.GreaterThan(0f));
            AssertNoScatter();
        }

        [UnityTest]
        public IEnumerator PhysicalHitOnTheManifestedSpecter_DealsDamageWithoutScatter()
        {
            yield return Begin();
            yield return MoveTo(SpecterStateType.Recuperacion, Vector2.down);

            yield return Hit(DamageType.Physical);

            Assert.That(_damage.LastResult.AppliedDamage, Is.GreaterThan(0f));
            AssertNoScatter();
        }

        [UnityTest]
        public IEnumerator HitDuringTheFade_DoesNotScatter()
        {
            yield return Begin();
            yield return MoveTo(SpecterStateType.Desvanecimiento, Vector2.down);

            yield return Hit(DamageType.Physical);

            AssertNoScatter();
        }

        [UnityTest]
        public IEnumerator FreshSpawn_DoesNotScatter()
        {
            yield return Begin();

            AssertNoScatter();
        }

        private float Health() => _specter.GetComponent<EnemyCharacter>().Health;

        private void AssertNoScatter()
        {
            Assert.That(_specter.AbsorbedPhysicalHitCount, Is.EqualTo(0));
            Assert.That(_scatter.GetCurrentAnimatorStateInfo(0).IsName(SpecterScatterObserver.EmptyStateName), Is.True);
        }

        private IEnumerator Hit(DamageType damageType)
        {
            _damage.DamageType = damageType;
            _damage.DamageAmount = 5f;
            _damage.IsRequested = true;
            int frames = 300;
            while (_damage.IsRequested && frames-- > 0) yield return null;
            Assert.That(_damage.IsRequested, Is.False, "The hit was not consumed by a simulation tick.");
            yield return AudioTestKit.WaitFrames(4);
        }

        private void AssertPlaying(string stateName)
        {
            Assert.That(_animator.isActiveAndEnabled, Is.True, "The Specter body Animator must be enabled.");
            AnimatorStateInfo info = _animator.GetCurrentAnimatorStateInfo(0);
            Assert.That(info.IsName(stateName), Is.True,
                $"Expected '{stateName}' for {_specter.CurrentState} facing {_specter.FacingDirection}.");
        }

        private IEnumerator MoveTo(SpecterStateType state, Vector2 facing)
        {
            _driver.Facing = facing;
            _driver.Request(state);
            int frames = 300;
            while (_driver.IsRequested && frames-- > 0) yield return null;
            Assert.That(_driver.IsRequested, Is.False, "The state request was not consumed by a simulation tick.");
            // Let Render present the state and the Animator evaluate it.
            yield return AudioTestKit.WaitFrames(4);
        }

        private IEnumerator Begin()
        {
            yield return _fixture.Start("SpecterVisualRunner", typeof(SpecterStateSimulationDriver), typeof(EnemyFatalDamageSimulationDriver));
            _driver = _fixture.Root.GetComponent<SpecterStateSimulationDriver>();
            _damage = _fixture.Root.GetComponent<EnemyFatalDamageSimulationDriver>();

            NetworkObject spawned = _fixture.Runner.Spawn(_fixture.Load(SpecterPrefabGuid), Vector3.zero, Quaternion.identity);
            _specter = spawned.GetComponent<SpecterAIController>();
            Assert.That(_specter, Is.Not.Null);
            // Keep the AI still: only the driver moves the state.
            _specter.enabled = false;
            _driver.Target = _specter;

            var presenter = spawned.GetComponent<SpecterVisualPresenter>();
            Assert.That(presenter, Is.Not.Null);
            _animator = spawned.transform.Find("Body").GetComponent<Animator>();
            _body = _animator.GetComponent<SpriteRenderer>();
            Transform overlay = spawned.transform.Find("ScatterOverlay");
            Assert.That(overlay, Is.Not.Null, "The Specter needs a ScatterOverlay child.");
            _scatter = overlay.GetComponent<Animator>();
            _damage.Target = spawned.GetComponent<EnemyCharacter>();
            // The prefab's own resolver: the same damage path gameplay uses.
            _damage.Resolver = spawned.GetComponent<DamageResolver>();
            Assert.That(_damage.Resolver, Is.Not.Null);
            yield return AudioTestKit.WaitFrames(5);
            Assert.That(_specter.CurrentState, Is.EqualTo(SpecterStateType.Reposo));
        }
    }
}
#endif
