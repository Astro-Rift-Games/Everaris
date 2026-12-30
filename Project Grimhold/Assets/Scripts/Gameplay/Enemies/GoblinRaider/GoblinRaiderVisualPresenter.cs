using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.GoblinRaider
{
    /// <summary>
    /// Provisional placeholder visual presenter for Goblin Raider (GD-28 §2, US-106).
    /// Renders a hunched ~75% scale humanoid silhouette with a visible dagger and NO loot bag.
    /// Differentiates patrol, pursuit/attack, pickup-collect crouch, and fleeing sprint postures.
    /// Never reads Fusion [Networked] properties in Awake() or on unspawned objects.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class GoblinRaiderVisualPresenter : MonoBehaviour
    {
        private const int SlashArcSegments = 10;

        [SerializeField] private GoblinRaiderConfig _config;
        [SerializeField] private EnemyCharacter _character;
        [SerializeField] private EnemyMovementAIController _movement;
        [SerializeField] private GoblinRaiderAIController _raiderAi;
        [SerializeField] private GoblinRaiderDaggerAttack _daggerAttack;

        [Header("Provisional Silhouette Tuning")]
        [SerializeField] private Color _bodyColor = new Color(0.32f, 0.56f, 0.24f, 1f);
        [SerializeField] private Color _fleeTint = new Color(0.85f, 0.72f, 0.22f, 1f);
        [SerializeField] private Color _collectTint = new Color(0.25f, 0.78f, 0.58f, 1f);
        [SerializeField] private Color _daggerColor = new Color(0.86f, 0.88f, 0.92f, 1f);
        [SerializeField] private Color _slashVfxColor = new Color(0.95f, 0.92f, 0.65f, 0.9f);
        [SerializeField] private float _slashVfxDurationSeconds = 0.14f;

        private static Sprite s_cachedQuadSprite;

        private Transform _visualRoot;
        private SpriteRenderer _bodyRenderer;
        private SpriteRenderer _daggerRenderer;
        private LineRenderer _slashArcLine;
        private int _lastSlashSequence = -1;
        private float _slashVfxRemaining;

        private void Awake()
        {
            CacheDependencies();
            EnsureVisuals();
        }

        private void OnEnable()
        {
            CacheDependencies();
            if (_daggerAttack != null && _daggerAttack.Object != null && _daggerAttack.Object.IsValid)
            {
                _lastSlashSequence = _daggerAttack.SlashSequence;
            }
        }

        private void LateUpdate()
        {
            bool spawned = _character != null && _character.Object != null && _character.Object.IsValid;
            bool alive = !spawned || _character.IsAlive;

            if (_visualRoot != null && _visualRoot.gameObject.activeSelf != alive)
            {
                _visualRoot.gameObject.SetActive(alive);
            }

            if (!alive || !spawned)
            {
                HideSlashArc();
                return;
            }

            UpdatePosture();
            ObserveSlash();
            TickSlashArc();
        }

        private void UpdatePosture()
        {
            if (_visualRoot == null) return;

            float baseScale = _config != null ? _config.VisualScale : GoblinRaiderProfileRules.VisualScaleFactor;
            GoblinBehaviorPhase phase = _raiderAi != null && _raiderAi.Object != null && _raiderAi.Object.IsValid
                ? _raiderAi.CurrentPhase
                : GoblinBehaviorPhase.Normal;

            Vector2 facing = _movement != null && _movement.Object != null && _movement.Object.IsValid
                ? _movement.FacingDirection
                : Vector2.down;
            if (facing.sqrMagnitude < 0.0001f) facing = Vector2.down;
            facing.Normalize();

            float angleDeg = Mathf.Atan2(facing.y, facing.x) * Mathf.Rad2Deg;
            _visualRoot.localRotation = Quaternion.Euler(0f, 0f, angleDeg);

            switch (phase)
            {
                case GoblinBehaviorPhase.CollectingPickup:
                    _visualRoot.localScale = new Vector3(baseScale * 1.05f, baseScale * 0.72f, 1f);
                    if (_bodyRenderer != null) _bodyRenderer.color = _collectTint;
                    break;
                case GoblinBehaviorPhase.Fleeing:
                    float bob = Mathf.Sin(Time.time * 18f) * 0.05f;
                    _visualRoot.localScale = new Vector3(baseScale * (1.0f + bob), baseScale * (0.95f - bob), 1f);
                    if (_bodyRenderer != null) _bodyRenderer.color = _fleeTint;
                    break;
                default:
                    _visualRoot.localScale = new Vector3(baseScale, baseScale, 1f);
                    if (_bodyRenderer != null) _bodyRenderer.color = _bodyColor;
                    break;
            }
        }

        private void ObserveSlash()
        {
            if (_daggerAttack == null || _daggerAttack.Object == null || !_daggerAttack.Object.IsValid)
            {
                return;
            }

            int seq = _daggerAttack.SlashSequence;
            if (seq == _lastSlashSequence)
            {
                return;
            }

            bool play = _lastSlashSequence >= 0 && seq > _lastSlashSequence;
            _lastSlashSequence = seq;
            if (!play || _slashArcLine == null)
            {
                return;
            }

            Vector2 dir = _daggerAttack.LastSlashDirection.sqrMagnitude >= 0.0001f
                ? _daggerAttack.LastSlashDirection.normalized
                : Vector2.down;
            float baseAngle = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg;
            float halfArc = _daggerAttack.LastSlashArcDegrees * 0.5f;
            float reach = _config != null ? _config.AttackReach : GoblinRaiderProfileRules.AttackReach;
            Vector3 origin = transform.position;

            _slashArcLine.positionCount = SlashArcSegments + 1;
            for (int i = 0; i <= SlashArcSegments; i++)
            {
                float t = i / (float)SlashArcSegments;
                float rad = Mathf.Lerp(baseAngle - halfArc, baseAngle + halfArc, t) * Mathf.Deg2Rad;
                _slashArcLine.SetPosition(i, origin + new Vector3(Mathf.Cos(rad) * reach, Mathf.Sin(rad) * reach, 0f));
            }

            _slashArcLine.enabled = true;
            _slashVfxRemaining = _slashVfxDurationSeconds;
        }

        private void TickSlashArc()
        {
            if (_slashArcLine == null || !_slashArcLine.enabled) return;
            _slashVfxRemaining -= Time.deltaTime;
            if (_slashVfxRemaining <= 0f) HideSlashArc();
        }

        private void HideSlashArc()
        {
            if (_slashArcLine != null) _slashArcLine.enabled = false;
        }

        private void EnsureVisuals()
        {
            Sprite quad = GetOrCreateQuadSprite();
            if (_visualRoot == null)
            {
                Transform existing = transform.Find("GoblinRaiderPlaceholderVisuals");
                if (existing != null)
                {
                    _visualRoot = existing;
                }
                else
                {
                    var rootGo = new GameObject("GoblinRaiderPlaceholderVisuals");
                    rootGo.transform.SetParent(transform, false);
                    rootGo.transform.localPosition = new Vector3(0f, 0.35f, 0f);
                    _visualRoot = rootGo.transform;
                }
            }

            if (_bodyRenderer == null)
            {
                var bodyGo = new GameObject("GoblinBody");
                bodyGo.transform.SetParent(_visualRoot, false);
                bodyGo.transform.localScale = new Vector3(0.65f, 0.85f, 1f);
                _bodyRenderer = bodyGo.AddComponent<SpriteRenderer>();
                _bodyRenderer.sprite = quad;
                _bodyRenderer.color = _bodyColor;
                _bodyRenderer.sortingOrder = 10;
            }

            if (_daggerRenderer == null)
            {
                var daggerGo = new GameObject("GoblinDagger");
                daggerGo.transform.SetParent(_visualRoot, false);
                daggerGo.transform.localPosition = new Vector3(0.42f, -0.18f, 0f);
                daggerGo.transform.localScale = new Vector3(0.42f, 0.10f, 1f);
                _daggerRenderer = daggerGo.AddComponent<SpriteRenderer>();
                _daggerRenderer.sprite = quad;
                _daggerRenderer.color = _daggerColor;
                _daggerRenderer.sortingOrder = 11;
            }

            if (_slashArcLine == null)
            {
                var lineGo = new GameObject("GoblinSlashArcVfx");
                lineGo.transform.SetParent(transform, false);
                _slashArcLine = lineGo.AddComponent<LineRenderer>();
                _slashArcLine.useWorldSpace = true;
                _slashArcLine.startWidth = 0.06f;
                _slashArcLine.endWidth = 0.03f;
                _slashArcLine.startColor = _slashVfxColor;
                _slashArcLine.endColor = new Color(_slashVfxColor.r, _slashVfxColor.g, _slashVfxColor.b, 0.15f);
                _slashArcLine.sortingOrder = 14;
                _slashArcLine.enabled = false;
                Shader shader = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default") ?? Shader.Find("Sprites/Default");
                if (shader != null) _slashArcLine.material = new Material(shader);
            }
        }

        private static Sprite GetOrCreateQuadSprite()
        {
            if (s_cachedQuadSprite != null) return s_cachedQuadSprite;
            var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            tex.SetPixel(0, 0, Color.white);
            tex.Apply();
            s_cachedQuadSprite = Sprite.Create(tex, new Rect(0, 0, 1, 1), new Vector2(0.5f, 0.5f), 1f);
            return s_cachedQuadSprite;
        }

        private void CacheDependencies()
        {
            if (_character == null) _character = GetComponent<EnemyCharacter>();
            if (_movement == null) _movement = GetComponent<EnemyMovementAIController>();
            if (_raiderAi == null) _raiderAi = GetComponent<GoblinRaiderAIController>();
            if (_daggerAttack == null) _daggerAttack = GetComponent<GoblinRaiderDaggerAttack>();
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            CacheDependencies();
        }
#endif
    }
}
