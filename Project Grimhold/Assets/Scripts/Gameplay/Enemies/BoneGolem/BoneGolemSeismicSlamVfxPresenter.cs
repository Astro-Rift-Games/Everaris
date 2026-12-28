using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.BoneGolem
{
    /// <summary>
    /// Client-side diegetic surface VFX and audio presenter for the Bone Golem (GD-28 §§2, 9, 10, CA-23, CA-24).
    /// Renders provisional dormant/incorporating visual silhouette states, ground dust/tremors during anticipation,
    /// central stone/bone debris on impact, and a radial propagating surface wave front without any UI circle overlays.
    /// Ready for replacement/extension when ART-54 / ART-55 / SFX-10 assets arrive.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class BoneGolemSeismicSlamVfxPresenter : MonoBehaviour
    {
        private const string CueActivate = "golem_activate";
        private const string CueAnticipation = "golem_slam_anticipation";
        private const string CueImpact = "golem_slam_impact";
        private const string CueWave = "golem_slam_wave";

        [Header("Dependencies")]
        [SerializeField] private BoneGolemSeismicSlamAttack _slamAttack;
        [SerializeField] private EnemyMovementAIController _movementController;
        [SerializeField] private EnemyAudioPresenter _audioPresenter;
        [SerializeField] private SpriteRenderer _bodyRenderer;
        [SerializeField] private Animator _animator;

        [Header("Provisional Silhouette Tuning (until ART-54)")]
        [SerializeField] private Vector3 _dormantScale = new Vector3(1.45f, 0.72f, 1f);
        [SerializeField] private Vector3 _activeScale = new Vector3(1.65f, 1.65f, 1f);
        [SerializeField] private Color _dormantColor = new Color(0.58f, 0.55f, 0.48f, 1f);
        [SerializeField] private Color _activeColor = new Color(0.86f, 0.81f, 0.70f, 1f);
        [SerializeField] private Color _anticipationTint = new Color(1.0f, 0.88f, 0.68f, 1f);

        private ParticleSystem _anticipationDustParticles;
        private ParticleSystem _impactDebrisParticles;
        private ParticleSystem _waveFrontParticles;

        private bool _lastActivating;
        private int _lastAnticipationSeq = -1;
        private int _lastImpactSeq = -1;
        private int _lastCancelSeq = -1;
        private bool _lastWaveActive;
        private float _lastWaveEmittedRadius;

        private void Awake()
        {
            CacheDependencies();
            EnsureDiegeticSurfaceParticles();
        }

        private void OnEnable()
        {
            CacheDependencies();
            SyncSequenceBaselines();
        }

        private void Update()
        {
            if (_slamAttack == null || _slamAttack.Object == null || !_slamAttack.Object.IsValid)
            {
                return;
            }

            UpdateVisualSilhouette();
            HandleReplicatedSequences();
            UpdateWaveFrontDebris();
        }

        private void SyncSequenceBaselines()
        {
            if (_slamAttack != null && _slamAttack.Object != null && _slamAttack.Object.IsValid)
            {
                _lastAnticipationSeq = _slamAttack.SlamAnticipationSequence;
                _lastImpactSeq = _slamAttack.SlamImpactSequence;
                _lastCancelSeq = _slamAttack.SlamCancelSequence;
                _lastWaveActive = _slamAttack.IsWaveActive;
            }

            if (_movementController != null && _movementController.Object != null && _movementController.Object.IsValid)
            {
                _lastActivating = _movementController.IsActivating;
            }
        }

        private void UpdateVisualSilhouette()
        {
            bool dormant = _movementController != null && _movementController.IsDormant;
            bool activating = _movementController != null && _movementController.IsActivating;
            bool anticipating = _slamAttack != null && _slamAttack.IsAnticipatingSlam;

            if (activating && !_lastActivating)
            {
                _audioPresenter?.PlayAudio(CueActivate);
            }
            _lastActivating = activating;

            if (_bodyRenderer != null)
            {
                Transform targetTransform = _bodyRenderer.transform;
                if (dormant)
                {
                    targetTransform.localScale = _dormantScale;
                    _bodyRenderer.color = _dormantColor;
                }
                else if (activating)
                {
                    targetTransform.localScale = Vector3.Lerp(targetTransform.localScale, _activeScale, Time.deltaTime * 4f);
                    _bodyRenderer.color = Color.Lerp(_dormantColor, _activeColor, 0.5f);
                }
                else
                {
                    targetTransform.localScale = _activeScale;
                    _bodyRenderer.color = anticipating ? _anticipationTint : _activeColor;
                }

                // Temporary animated pose hold while resting as a pile of bones.
                if (_animator != null && _animator.enabled == dormant)
                {
                    _animator.enabled = !dormant;
                }
            }
        }

        private void HandleReplicatedSequences()
        {
            int antSeq = _slamAttack.SlamAnticipationSequence;
            if (antSeq != _lastAnticipationSeq)
            {
                _lastAnticipationSeq = antSeq;
                BeginAnticipationSurfaceFeedback(_slamAttack.FixedImpactCenter);
            }

            int cancelSeq = _slamAttack.SlamCancelSequence;
            if (cancelSeq != _lastCancelSeq)
            {
                _lastCancelSeq = cancelSeq;
                StopAnticipationSurfaceFeedback();
            }

            int impSeq = _slamAttack.SlamImpactSequence;
            if (impSeq != _lastImpactSeq)
            {
                _lastImpactSeq = impSeq;
                StopAnticipationSurfaceFeedback();
                TriggerDirectImpactDebris(_slamAttack.FixedImpactCenter);
            }
        }

        private void UpdateWaveFrontDebris()
        {
            bool waveActive = _slamAttack.IsWaveActive;
            if (waveActive && !_lastWaveActive)
            {
                _lastWaveEmittedRadius = _slamAttack.Config != null ? _slamAttack.Config.WaveStartRadius : 2.5f;
                _audioPresenter?.PlayAudio(CueWave);
            }
            _lastWaveActive = waveActive;

            if (!waveActive || _waveFrontParticles == null)
            {
                return;
            }

            float radius = _slamAttack.CurrentWaveRadius;
            if (radius - _lastWaveEmittedRadius >= 0.2f || radius <= _lastWaveEmittedRadius)
            {
                EmitRadialDustRing(_slamAttack.FixedImpactCenter, Mathf.Max(0.5f, radius), 22);
                _lastWaveEmittedRadius = radius;
            }
        }

        private void BeginAnticipationSurfaceFeedback(Vector2 impactCenter)
        {
            if (_anticipationDustParticles != null)
            {
                _anticipationDustParticles.transform.position = new Vector3(impactCenter.x, impactCenter.y, transform.position.z);
                _anticipationDustParticles.Play();
            }

            _audioPresenter?.PlayAudio(CueAnticipation);
        }

        private void StopAnticipationSurfaceFeedback()
        {
            if (_anticipationDustParticles != null && _anticipationDustParticles.isPlaying)
            {
                _anticipationDustParticles.Stop(withChildren: true, ParticleSystemStopBehavior.StopEmittingAndClear);
            }
        }

        private void TriggerDirectImpactDebris(Vector2 impactCenter)
        {
            if (_impactDebrisParticles != null)
            {
                _impactDebrisParticles.transform.position = new Vector3(impactCenter.x, impactCenter.y, transform.position.z);
                _impactDebrisParticles.Play();
            }

            _audioPresenter?.PlayAudio(CueImpact);
        }

        private void EmitRadialDustRing(Vector2 center, float radius, int particleCount)
        {
            float z = transform.position.z;
            for (int i = 0; i < particleCount; i++)
            {
                float angle = (i / (float)particleCount) * Mathf.PI * 2f;
                Vector3 pos = new Vector3(center.x + Mathf.Cos(angle) * radius, center.y + Mathf.Sin(angle) * radius, z);
                var emitParams = new ParticleSystem.EmitParams
                {
                    position = pos,
                    velocity = new Vector3(Mathf.Cos(angle) * 1.4f, Mathf.Sin(angle) * 1.4f, 0f)
                };
                _waveFrontParticles.Emit(emitParams, 1);
            }
        }

        private void EnsureDiegeticSurfaceParticles()
        {
            if (_anticipationDustParticles == null)
            {
                _anticipationDustParticles = CreateGroundDustSystem(
                    "SlamAnticipationDustVfx",
                    new Color(0.68f, 0.62f, 0.52f, 0.55f),
                    startSize: 0.18f,
                    lifetime: 0.55f,
                    emissionRate: 18f,
                    shapeRadius: 1.8f,
                    looping: true);
            }

            if (_impactDebrisParticles == null)
            {
                _impactDebrisParticles = CreateGroundDustSystem(
                    "SlamImpactDebrisVfx",
                    new Color(0.55f, 0.49f, 0.42f, 0.85f),
                    startSize: 0.26f,
                    lifetime: 0.5f,
                    emissionRate: 0f,
                    shapeRadius: 2.2f,
                    looping: false,
                    burstCount: 28);
            }

            if (_waveFrontParticles == null)
            {
                _waveFrontParticles = CreateGroundDustSystem(
                    "SlamWaveFrontDustVfx",
                    new Color(0.75f, 0.70f, 0.60f, 0.75f),
                    startSize: 0.22f,
                    lifetime: 0.35f,
                    emissionRate: 0f,
                    shapeRadius: 0.1f,
                    looping: false,
                    useWorldSimulation: true);
            }
        }

        private ParticleSystem CreateGroundDustSystem(
            string objectName,
            Color color,
            float startSize,
            float lifetime,
            float emissionRate,
            float shapeRadius,
            bool looping,
            int burstCount = 0,
            bool useWorldSimulation = false)
        {
            var go = new GameObject(objectName);
            go.SetActive(false);
            go.transform.SetParent(transform, false);
            var ps = go.AddComponent<ParticleSystem>();

            var main = ps.main;
            main.playOnAwake = false;
            main.loop = looping;
            main.duration = lifetime;
            main.startLifetime = lifetime;
            main.startSize = startSize;
            main.startSpeed = burstCount > 0 ? 1.8f : 0.4f;
            main.startColor = color;
            main.simulationSpace = useWorldSimulation
                ? ParticleSystemSimulationSpace.World
                : ParticleSystemSimulationSpace.Local;

            var emission = ps.emission;
            emission.rateOverTime = emissionRate;
            if (burstCount > 0)
            {
                emission.SetBursts(new[] { new ParticleSystem.Burst(0f, (short)burstCount) });
            }

            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Circle;
            shape.radius = shapeRadius;

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.sortingOrder = 5;
            go.SetActive(true);
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            return ps;
        }

        private void CacheDependencies()
        {
            if (_slamAttack == null) _slamAttack = GetComponent<BoneGolemSeismicSlamAttack>();
            if (_movementController == null) _movementController = GetComponent<EnemyMovementAIController>();
            if (_audioPresenter == null) _audioPresenter = GetComponent<EnemyAudioPresenter>();
            if (_bodyRenderer == null) _bodyRenderer = GetComponentInChildren<SpriteRenderer>(true);
            if (_animator == null) _animator = GetComponentInChildren<Animator>(true);
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            CacheDependencies();
        }
#endif
    }
}
