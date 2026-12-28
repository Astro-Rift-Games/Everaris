using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.SkeletonWarrior
{
    /// <summary>
    /// Client-side provisional diegetic visual and audio hook presenter for the Skeleton Warrior
    /// (until ART-53 and SFX-09 ship). Keeps profile equipment permanently visible (CA-02), reflects
    /// raised/lowered shield posture, spawns brief metallic block sparks, and renders slash arc VFX
    /// alternating hands for the Offensive double slash.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class SkeletonWarriorVisualPresenter : MonoBehaviour
    {
        private const string CueShieldBlock = "warrior_shield_block";
        private const string CueSlash = "warrior_slash";
        private const int SlashArcSegments = 12;

        [Header("Configuration")]
        [SerializeField] private SkeletonWarriorProfileConfig _config;

        [Header("Dependencies")]
        [SerializeField] private EnemyCharacter _character;
        [SerializeField] private EnemyMovementAIController _movement;
        [SerializeField] private SkeletonWarriorShieldDefenseController _shieldController;
        [SerializeField] private SkeletonWarriorSlashAttack _slashAttack;
        [SerializeField] private EnemyAudioPresenter _audioPresenter;

        [Header("Provisional Silhouette Tuning (until ART-53)")]
        [SerializeField] private Color _swordColor = new Color(0.84f, 0.87f, 0.92f, 1f);
        [SerializeField] private Color _shieldRaisedColor = new Color(0.55f, 0.72f, 0.96f, 1f);
        [SerializeField] private Color _shieldLoweredColor = new Color(0.45f, 0.48f, 0.52f, 0.65f);
        [SerializeField] private Color _slashVfxColor = new Color(0.95f, 0.95f, 1f, 0.85f);
        [SerializeField] private float _slashVfxDurationSeconds = 0.16f;

        private static Sprite s_cachedQuadSprite;

        private Transform _equipmentRoot;
        private SpriteRenderer _primarySwordRenderer;
        private SpriteRenderer _secondaryWeaponRenderer;
        private LineRenderer _slashArcLine;
        private ParticleSystem _blockSparkParticles;

        private int _lastBlockSequence = -1;
        private int _lastSlashSequence = -1;
        private float _slashVfxRemaining;

        private void Awake()
        {
            CacheDependencies();
            EnsureProvisionalEquipmentVisuals();
        }

        private void OnEnable()
        {
            CacheDependencies();
            SyncBaselines();
        }

        private void Update()
        {
            bool alive = _character == null || _character.IsAlive;
            if (_equipmentRoot != null && _equipmentRoot.gameObject.activeSelf != alive)
            {
                _equipmentRoot.gameObject.SetActive(alive);
            }

            if (!alive)
            {
                HideSlashArc();
                return;
            }

            UpdateEquipmentPose();
            ObserveShieldBlock();
            ObserveSlash();
            TickSlashArc();
        }

        private void SyncBaselines()
        {
            if (_shieldController != null && _shieldController.Object != null && _shieldController.Object.IsValid)
            {
                _lastBlockSequence = _shieldController.ShieldBlockSequence;
            }

            if (_slashAttack != null && _slashAttack.Object != null && _slashAttack.Object.IsValid)
            {
                _lastSlashSequence = _slashAttack.SlashSequence;
            }
        }

        private void UpdateEquipmentPose()
        {
            if (_equipmentRoot == null)
            {
                return;
            }

            Vector2 facing = _movement != null && _movement.Object != null && _movement.Object.IsValid
                ? _movement.FacingDirection
                : Vector2.down;
            if (facing.sqrMagnitude < 0.0001f)
            {
                facing = Vector2.down;
            }

            facing.Normalize();
            float facingAngleDeg = Mathf.Atan2(facing.y, facing.x) * Mathf.Rad2Deg;
            _equipmentRoot.localRotation = Quaternion.Euler(0f, 0f, facingAngleDeg);

            bool hasShield = _config != null && _config.HasShield;
            if (_secondaryWeaponRenderer != null)
            {
                if (hasShield)
                {
                    bool raised = _shieldController != null &&
                                  _shieldController.Object != null &&
                                  _shieldController.Object.IsValid &&
                                  _shieldController.IsShieldRaised;
                    _secondaryWeaponRenderer.color = raised ? _shieldRaisedColor : _shieldLoweredColor;
                    _secondaryWeaponRenderer.transform.localPosition = raised
                        ? new Vector3(0.46f, 0.0f, 0f)
                        : new Vector3(0.24f, 0.36f, 0f);
                    _secondaryWeaponRenderer.transform.localScale = raised
                        ? new Vector3(0.18f, 0.78f, 1f)
                        : new Vector3(0.16f, 0.48f, 1f);
                }
                else
                {
                    _secondaryWeaponRenderer.color = _swordColor;
                    _secondaryWeaponRenderer.transform.localPosition = new Vector3(0.26f, 0.34f, 0f);
                    _secondaryWeaponRenderer.transform.localScale = new Vector3(0.55f, 0.12f, 1f);
                }
            }
        }

        private void ObserveShieldBlock()
        {
            if (_shieldController == null || _shieldController.Object == null || !_shieldController.Object.IsValid)
            {
                return;
            }

            int seq = _shieldController.ShieldBlockSequence;
            if (seq == _lastBlockSequence)
            {
                return;
            }

            bool shouldPlay = _lastBlockSequence >= 0 && seq > _lastBlockSequence;
            _lastBlockSequence = seq;
            if (!shouldPlay)
            {
                return;
            }

            if (_blockSparkParticles != null)
            {
                Vector2 impact = _shieldController.LastBlockImpactPoint;
                _blockSparkParticles.transform.position = new Vector3(impact.x, impact.y, transform.position.z);
                _blockSparkParticles.Play();
            }

            _audioPresenter?.PlayAudio(CueShieldBlock);
        }

        private void ObserveSlash()
        {
            if (_slashAttack == null || _slashAttack.Object == null || !_slashAttack.Object.IsValid)
            {
                return;
            }

            int seq = _slashAttack.SlashSequence;
            if (seq == _lastSlashSequence)
            {
                return;
            }

            bool shouldPlay = _lastSlashSequence >= 0 && seq > _lastSlashSequence;
            _lastSlashSequence = seq;
            if (!shouldPlay)
            {
                return;
            }

            ShowSlashArc(
                _slashAttack.LastSlashDirection,
                _slashAttack.LastSlashArcDegrees,
                _config != null ? _config.SlashReach : SkeletonWarriorProfileRules.AttackReach,
                _slashAttack.LastSlashHandIndex);
            _audioPresenter?.PlayAudio(CueSlash);
        }

        private void ShowSlashArc(Vector2 direction, float arcDegrees, float reach, byte handIndex)
        {
            if (_slashArcLine == null)
            {
                return;
            }

            Vector2 dir = direction.sqrMagnitude >= 0.0001f ? direction.normalized : Vector2.down;
            float baseAngle = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg;
            float halfArc = arcDegrees * 0.5f;
            float startDeg = handIndex == 0 ? baseAngle - halfArc : baseAngle + halfArc;
            float endDeg = handIndex == 0 ? baseAngle + halfArc : baseAngle - halfArc;

            Vector3 origin = transform.position;
            _slashArcLine.positionCount = SlashArcSegments + 1;
            for (int i = 0; i <= SlashArcSegments; i++)
            {
                float t = i / (float)SlashArcSegments;
                float angleRad = Mathf.Lerp(startDeg, endDeg, t) * Mathf.Deg2Rad;
                Vector3 pt = origin + new Vector3(Mathf.Cos(angleRad) * reach, Mathf.Sin(angleRad) * reach, 0f);
                _slashArcLine.SetPosition(i, pt);
            }

            _slashArcLine.enabled = true;
            _slashVfxRemaining = _slashVfxDurationSeconds;
        }

        private void TickSlashArc()
        {
            if (_slashArcLine == null || !_slashArcLine.enabled)
            {
                return;
            }

            _slashVfxRemaining -= Time.deltaTime;
            if (_slashVfxRemaining <= 0f)
            {
                HideSlashArc();
            }
        }

        private void HideSlashArc()
        {
            if (_slashArcLine != null)
            {
                _slashArcLine.enabled = false;
            }
        }

        private void EnsureProvisionalEquipmentVisuals()
        {
            if (_equipmentRoot == null)
            {
                Transform existing = transform.Find("WarriorEquipmentVisuals");
                if (existing != null)
                {
                    _equipmentRoot = existing;
                }
                else
                {
                    var rootGo = new GameObject("WarriorEquipmentVisuals");
                    rootGo.transform.SetParent(transform, false);
                    rootGo.transform.localPosition = new Vector3(0f, 0.45f, 0f);
                    _equipmentRoot = rootGo.transform;
                }
            }

            Sprite quad = GetOrCreateQuadSprite();
            if (_primarySwordRenderer == null)
            {
                var swordGo = new GameObject("PrimarySword");
                swordGo.transform.SetParent(_equipmentRoot, false);
                swordGo.transform.localPosition = new Vector3(0.28f, -0.32f, 0f);
                swordGo.transform.localScale = new Vector3(0.58f, 0.12f, 1f);
                _primarySwordRenderer = swordGo.AddComponent<SpriteRenderer>();
                _primarySwordRenderer.sprite = quad;
                _primarySwordRenderer.color = _swordColor;
                _primarySwordRenderer.sortingOrder = 11;
            }

            if (_secondaryWeaponRenderer == null)
            {
                bool hasShield = _config != null && _config.HasShield;
                var offGo = new GameObject(hasShield ? "Shield" : "OffhandSword");
                offGo.transform.SetParent(_equipmentRoot, false);
                offGo.transform.localPosition = hasShield ? new Vector3(0.46f, 0f, 0f) : new Vector3(0.26f, 0.34f, 0f);
                offGo.transform.localScale = hasShield ? new Vector3(0.18f, 0.78f, 1f) : new Vector3(0.55f, 0.12f, 1f);
                _secondaryWeaponRenderer = offGo.AddComponent<SpriteRenderer>();
                _secondaryWeaponRenderer.sprite = quad;
                _secondaryWeaponRenderer.color = hasShield ? _shieldLoweredColor : _swordColor;
                _secondaryWeaponRenderer.sortingOrder = 12;
            }

            if (_slashArcLine == null)
            {
                var lineGo = new GameObject("WarriorSlashArcVfx");
                lineGo.transform.SetParent(transform, false);
                _slashArcLine = lineGo.AddComponent<LineRenderer>();
                _slashArcLine.useWorldSpace = true;
                _slashArcLine.startWidth = 0.08f;
                _slashArcLine.endWidth = 0.04f;
                _slashArcLine.startColor = _slashVfxColor;
                _slashArcLine.endColor = new Color(_slashVfxColor.r, _slashVfxColor.g, _slashVfxColor.b, 0.2f);
                _slashArcLine.sortingOrder = 14;
                _slashArcLine.enabled = false;
                Shader shader = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default") ?? Shader.Find("Sprites/Default");
                if (shader != null)
                {
                    _slashArcLine.material = new Material(shader);
                }
            }

            if (_blockSparkParticles == null)
            {
                var psGo = new GameObject("WarriorBlockSparkVfx");
                psGo.SetActive(false);
                psGo.transform.SetParent(transform, false);
                _blockSparkParticles = psGo.AddComponent<ParticleSystem>();
                var main = _blockSparkParticles.main;
                main.playOnAwake = false;
                main.loop = false;
                main.duration = 0.2f;
                main.startLifetime = 0.18f;
                main.startSize = 0.12f;
                main.startSpeed = 2.6f;
                main.startColor = new Color(1f, 0.92f, 0.65f, 1f);
                var emission = _blockSparkParticles.emission;
                emission.rateOverTime = 0f;
                emission.SetBursts(new[] { new ParticleSystem.Burst(0f, 10) });
                var shape = _blockSparkParticles.shape;
                shape.shapeType = ParticleSystemShapeType.Circle;
                shape.radius = 0.15f;
                psGo.GetComponent<ParticleSystemRenderer>().sortingOrder = 15;
                psGo.SetActive(true);
                _blockSparkParticles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            }
        }

        private static Sprite GetOrCreateQuadSprite()
        {
            if (s_cachedQuadSprite != null)
            {
                return s_cachedQuadSprite;
            }

            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            Color white = Color.white;
            tex.SetPixels(new[] { white, white, white, white });
            tex.Apply();
            s_cachedQuadSprite = Sprite.Create(tex, new Rect(0, 0, 2, 2), new Vector2(0.5f, 0.5f), 2f);
            s_cachedQuadSprite.hideFlags = HideFlags.HideAndDontSave;
            return s_cachedQuadSprite;
        }

        private void CacheDependencies()
        {
            if (_character == null) _character = GetComponent<EnemyCharacter>();
            if (_movement == null) _movement = GetComponent<EnemyMovementAIController>();
            if (_shieldController == null) _shieldController = GetComponent<SkeletonWarriorShieldDefenseController>();
            if (_slashAttack == null) _slashAttack = GetComponent<SkeletonWarriorSlashAttack>();
            if (_audioPresenter == null) _audioPresenter = GetComponent<EnemyAudioPresenter>();
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            CacheDependencies();
        }
#endif
    }
}
