using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.CatacombsBat
{
    /// <summary>
    /// Neutral provisional visual presenter for Catacombs Bat (no final art, animations, VFX or audio).
    /// Renders a compact ~50% scale silhouette with simple wing oscillation, brief bite lunge,
    /// damage flash and grounded motionless death pose. Zero ParticleSystems created.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CatacombsBatVisualPresenter : MonoBehaviour
    {
        private static Sprite s_cachedQuadSprite;

        [SerializeField] private CatacombsBatConfig _config;
        [SerializeField] private Color _bodyColor = new Color(0.22f, 0.16f, 0.28f, 1f);
        [SerializeField] private Color _wingColor = new Color(0.32f, 0.22f, 0.38f, 1f);
        [SerializeField] private Color _flashColor = new Color(1f, 0.85f, 0.85f, 1f);

        private EnemyCharacter _character;
        private EnemyMovementAIController _movement;
        private CatacombsBatBiteAttack _biteAttack;

        private Transform _visualRoot;
        private SpriteRenderer _bodyRenderer;
        private SpriteRenderer _leftWingRenderer;
        private SpriteRenderer _rightWingRenderer;

        private int _lastBiteSequence;
        private bool _hasObservedHealth;
        private float _lastObservedHealth;
        private float _flashRemaining;
        private float _lungeRemaining;
        private Vector2 _lungeDirection = Vector2.down;
        private float _flapPhase;

        private void Awake()
        {
            CacheDependencies();
            _flapPhase = (GetHashCode() & 0xFF) * 0.13f;
            EnsurePlaceholderVisuals();
            HideInheritedBaseSprite();
        }

        private void OnEnable()
        {
            // The hits and bites of the time that it was disabled must not play now.
            _hasObservedHealth = false;
            _flashRemaining = 0f;
            _lungeRemaining = 0f;
            if (_biteAttack != null && _biteAttack.StateBufferIsValid) _lastBiteSequence = _biteAttack.BiteSequence;
        }

        private void LateUpdate()
        {
            if (_visualRoot == null)
            {
                return;
            }

            float scale = _config != null ? _config.VisualScale : CatacombsBatProfileRules.VisualScaleFactor;
            bool hasSpawnedCharacter = _character != null && _character.Object != null && _character.Object.IsValid;
            bool hasSpawnedMovement = _movement != null && _movement.Object != null && _movement.Object.IsValid;
            bool isAlive = !hasSpawnedCharacter || _character.IsAlive;

            if (hasSpawnedCharacter)
            {
                float currentHealth = _character.Health;
                if (_hasObservedHealth && currentHealth < _lastObservedHealth - 0.01f)
                {
                    _flashRemaining = 0.12f;
                }
                _lastObservedHealth = currentHealth;
                _hasObservedHealth = true;
            }

            if (_biteAttack != null && _biteAttack.Object != null && _biteAttack.Object.IsValid)
            {
                if (_biteAttack.BiteSequence != _lastBiteSequence)
                {
                    _lastBiteSequence = _biteAttack.BiteSequence;
                    _lungeRemaining = 0.14f;
                    _lungeDirection = _biteAttack.LastBiteDirection.sqrMagnitude > 0.001f
                        ? _biteAttack.LastBiteDirection.normalized
                        : Vector2.down;
                }
            }

            if (_flashRemaining > 0f)
            {
                _flashRemaining = Mathf.Max(0f, _flashRemaining - Time.deltaTime);
            }

            if (_lungeRemaining > 0f)
            {
                _lungeRemaining = Mathf.Max(0f, _lungeRemaining - Time.deltaTime);
            }

            if (!isAlive)
            {
                _visualRoot.localPosition = new Vector3(0f, 0.05f, 0f);
                _visualRoot.localRotation = Quaternion.Euler(0f, 0f, 90f);
                _visualRoot.localScale = new Vector3(scale, scale * 0.6f, 1f);
                ApplyTint(new Color(_bodyColor.r * 0.7f, _bodyColor.g * 0.7f, _bodyColor.b * 0.7f, 0.85f),
                          new Color(_wingColor.r * 0.7f, _wingColor.g * 0.7f, _wingColor.b * 0.7f, 0.85f));
                return;
            }

            bool isPursuing = hasSpawnedMovement && (bool)_movement.IsOnPursuit;
            float flapSpeed = isPursuing ? 18f : 11f;
            _flapPhase += Time.deltaTime * flapSpeed;

            float bob = Mathf.Sin(_flapPhase * 0.5f) * 0.08f;
            Vector2 lunge = _lungeRemaining > 0f ? _lungeDirection * (Mathf.Sin((_lungeRemaining / 0.14f) * Mathf.PI) * 0.2f) : Vector2.zero;
            _visualRoot.localPosition = new Vector3(lunge.x, 0.45f + bob + lunge.y, 0f);
            _visualRoot.localRotation = Quaternion.identity;
            _visualRoot.localScale = new Vector3(scale, scale, 1f);

            float flapAngle = Mathf.Sin(_flapPhase) * 28f;
            if (_leftWingRenderer != null)
            {
                _leftWingRenderer.transform.localRotation = Quaternion.Euler(0f, 0f, flapAngle);
            }
            if (_rightWingRenderer != null)
            {
                _rightWingRenderer.transform.localRotation = Quaternion.Euler(0f, 0f, -flapAngle);
            }

            if (_flashRemaining > 0f)
            {
                ApplyTint(_flashColor, _flashColor);
            }
            else
            {
                ApplyTint(_bodyColor, _wingColor);
            }
        }

        private void ApplyTint(Color body, Color wing)
        {
            if (_bodyRenderer != null) _bodyRenderer.color = body;
            if (_leftWingRenderer != null) _leftWingRenderer.color = wing;
            if (_rightWingRenderer != null) _rightWingRenderer.color = wing;
        }

        private void EnsurePlaceholderVisuals()
        {
            Transform existing = transform.Find("BatPlaceholderVisuals");
            if (existing != null)
            {
                _visualRoot = existing;
                return;
            }

            Sprite quad = GetOrCreateQuadSprite();
            var rootGo = new GameObject("BatPlaceholderVisuals");
            rootGo.transform.SetParent(transform, false);
            _visualRoot = rootGo.transform;

            var bodyGo = new GameObject("Body");
            bodyGo.transform.SetParent(_visualRoot, false);
            bodyGo.transform.localScale = new Vector3(0.45f, 0.55f, 1f);
            _bodyRenderer = bodyGo.AddComponent<SpriteRenderer>();
            _bodyRenderer.sprite = quad;
            _bodyRenderer.color = _bodyColor;
            _bodyRenderer.sortingOrder = 14;

            var leftGo = new GameObject("LeftWing");
            leftGo.transform.SetParent(_visualRoot, false);
            leftGo.transform.localPosition = new Vector3(-0.42f, 0.08f, 0f);
            leftGo.transform.localScale = new Vector3(0.55f, 0.24f, 1f);
            _leftWingRenderer = leftGo.AddComponent<SpriteRenderer>();
            _leftWingRenderer.sprite = quad;
            _leftWingRenderer.color = _wingColor;
            _leftWingRenderer.sortingOrder = 13;

            var rightGo = new GameObject("RightWing");
            rightGo.transform.SetParent(_visualRoot, false);
            rightGo.transform.localPosition = new Vector3(0.42f, 0.08f, 0f);
            rightGo.transform.localScale = new Vector3(0.55f, 0.24f, 1f);
            _rightWingRenderer = rightGo.AddComponent<SpriteRenderer>();
            _rightWingRenderer.sprite = quad;
            _rightWingRenderer.color = _wingColor;
            _rightWingRenderer.sortingOrder = 13;
        }

        private void HideInheritedBaseSprite()
        {
            Transform baseBody = transform.Find("Body");
            if (baseBody != null && baseBody.TryGetComponent(out SpriteRenderer sr))
            {
                sr.enabled = false;
            }
            Transform weaponPivot = transform.Find("WeaponPivot");
            if (weaponPivot != null)
            {
                weaponPivot.gameObject.SetActive(false);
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
            if (_biteAttack == null) _biteAttack = GetComponent<CatacombsBatBiteAttack>();
        }
    }
}
