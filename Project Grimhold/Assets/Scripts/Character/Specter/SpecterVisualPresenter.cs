using UnityEngine;
using Fusion;

namespace ProjectGrimhold.Gameplay.Enemies.Specter
{
    /// <summary>
    /// Visual and client-side presentation for the Catacombs Specter (MVP US-78 / TASK-285, TASK-361).
    /// Plays the animation of the replicated state in the replicated facing (art ART-30 to ART-32), hides the body
    /// while Desvanecido, and renders the static 1.5m ground telegraph circle during attack channeling,
    /// progressively intensifying visual warning without altering its 1.5m radius.
    /// It never writes the renderer color, so hit reactions (HitFlash) own it.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(SpecterAIController))]
    public sealed class SpecterVisualPresenter : NetworkBehaviour, IStuckProjectileSurface
    {
        [Header("Visual Config")]
        [SerializeField] private SpriteRenderer _spriteRenderer;
        [SerializeField] private Animator _animator;
        [Tooltip("Overlay that plays the spectral dispersal when the incorporeal body absorbs a physical hit (ART-32).")]
        [SerializeField] private Animator _scatterAnimator;

        [Header("Telegraph Config")]
        [SerializeField] private LineRenderer _telegraphLine;
        [SerializeField] private Color _telegraphColor = new(0.9f, 0.2f, 0.2f, 0.6f);
        [SerializeField] private Color _detonationColor = new(1.0f, 0.8f, 0.2f, 0.9f);
        [SerializeField, Range(16, 64)] private int _telegraphSegments = 32;

        [Header("Dependencies")]
        [SerializeField] private SpecterAIController _controller;

        private readonly SpecterAnimationSelector _animationSelector = new();
        private readonly SpecterScatterObserver _scatterObserver = new();

        /// <summary>Arrows only stay embedded in the manifested body; read from replicated state on every peer.</summary>
        public bool HoldsStuckProjectiles =>
            _controller != null && Object != null && Object.IsValid &&
            SpecterRules.HoldsStuckProjectiles(_controller.CurrentState);

        private void Awake()
        {
            CacheDependencies();
            EnsureTelegraphLine();
        }

        // The Animator restarts when the object is enabled again, and the state may have changed meanwhile.
        private void OnEnable()
        {
            _animationSelector.Reset();
            _scatterObserver.Reset();
        }

        public override void Spawned()
        {
            CacheDependencies();
            EnsureTelegraphLine();
            // Fresh spawn and Host Migration restore both start from the replicated state, never a cached clip.
            _animationSelector.Reset();
            _scatterObserver.Reset();
            if (_spriteRenderer == null || _animator == null)
            {
                Debug.LogError($"{nameof(SpecterVisualPresenter)}: the Specter body needs a SpriteRenderer and an Animator; its animations will not play.", this);
            }

            if (_scatterAnimator == null)
            {
                Debug.LogError($"{nameof(SpecterVisualPresenter)}: no scatter overlay Animator; absorbed physical hits will show no dispersal.", this);
            }
        }

        public override void Render()
        {
            if (_controller == null) return;

            if (_spriteRenderer != null && _animator != null)
            {
                UpdateBodyPresentation(_controller.CurrentState, _controller.FacingDirection);
            }

            if (_scatterAnimator != null)
            {
                UpdateScatterPresentation();
            }

            UpdateTelegraphPresentation(_controller.CurrentState, _controller.AttackTargetPosition);
        }

        private void UpdateScatterPresentation()
        {
            bool isReadable = Object != null && Object.IsValid;
            if (_scatterObserver.Observe(isReadable, isReadable ? _controller.AbsorbedPhysicalHitCount : 0))
            {
                _scatterAnimator.Play(SpecterScatterObserver.ScatterStateName, 0, 0f);
            }
        }

        private void UpdateBodyPresentation(SpecterStateType state, Vector2 facing)
        {
            if (!_animationSelector.TryGetChange(state, facing, GetStateProgress(), out SpecterAnimationCommand command)) return;

            _spriteRenderer.enabled = command.Visible;
            if (!command.Visible) return;

            if (command.RestartFromBeginning)
            {
                _animator.Play(command.StateName, 0, command.EntryNormalizedTime);
                return;
            }

            // Same animation, new direction: keep the playback phase so the turn shows no jump.
            AnimatorStateInfo current = _animator.GetCurrentAnimatorStateInfo(0);
            _animator.Play(command.StateName, 0, current.normalizedTime - Mathf.Floor(current.normalizedTime));
        }

        private void UpdateTelegraphPresentation(SpecterStateType state, Vector2 center)
        {
            if (_telegraphLine == null) return;

            if (state == SpecterStateType.Canalizacion)
            {
                _telegraphLine.enabled = true;
                // Progressively intensify alpha and line width over the 1.25s channel without altering the 1.5m radius (§9 / TASK-285)
                float progress = GetStateProgress();
                float alpha = Mathf.Lerp(0.2f, 0.95f, progress);
                Color currentColor = new Color(_telegraphColor.r, _telegraphColor.g, _telegraphColor.b, alpha);
                _telegraphLine.startColor = currentColor;
                _telegraphLine.endColor = currentColor;
                float currentWidth = Mathf.Lerp(0.03f, 0.07f, progress);
                _telegraphLine.startWidth = currentWidth;
                _telegraphLine.endWidth = currentWidth;
                DrawCircle(center, SpecterRules.DetonationRadius);
            }
            else if (state == SpecterStateType.Detonacion)
            {
                _telegraphLine.enabled = true;
                _telegraphLine.startColor = _detonationColor;
                _telegraphLine.endColor = _detonationColor;
                _telegraphLine.startWidth = 0.08f;
                _telegraphLine.endWidth = 0.08f;
                DrawCircle(center, SpecterRules.DetonationRadius);
            }
            else
            {
                _telegraphLine.enabled = false;
            }
        }

        private void DrawCircle(Vector2 center, float radius)
        {
            if (_telegraphLine.positionCount != _telegraphSegments + 1)
            {
                _telegraphLine.positionCount = _telegraphSegments + 1;
            }

            float angleStep = 360f / _telegraphSegments;
            for (int i = 0; i <= _telegraphSegments; i++)
            {
                float angle = i * angleStep * Mathf.Deg2Rad;
                float x = center.x + Mathf.Cos(angle) * radius;
                float y = center.y + Mathf.Sin(angle) * radius;
                _telegraphLine.SetPosition(i, new Vector3(x, y, 0f));
            }
        }

        private float GetStateProgress()
        {
            if (_controller == null || Runner == null || _controller.StateTimer.ExpiredOrNotRunning(Runner))
            {
                return 1f;
            }

            float remaining = _controller.StateTimer.RemainingTime(Runner) ?? 0f;
            float totalDuration = _controller.CurrentState switch
            {
                SpecterStateType.Canalizacion => SpecterRules.ChannelDuration,
                SpecterStateType.Detonacion => SpecterRules.DetonationDuration,
                SpecterStateType.Recuperacion => SpecterRules.RecoveryDuration,
                SpecterStateType.Desvanecimiento => SpecterRules.FadeOutDuration,
                SpecterStateType.Desvanecido => SpecterRules.HiddenDuration,
                SpecterStateType.Reaparicion => SpecterRules.FadeInDuration,
                _ => 1f
            };

            if (totalDuration <= 0f) return 1f;
            return Mathf.Clamp01(1f - (remaining / totalDuration));
        }

        private void EnsureTelegraphLine()
        {
            if (_telegraphLine == null)
            {
                Transform child = transform.Find("TelegraphLine");
                if (child != null && child.TryGetComponent(out LineRenderer existingLine))
                {
                    _telegraphLine = existingLine;
                }
                else
                {
                    var lineObj = new GameObject("TelegraphLine");
                    lineObj.transform.SetParent(transform, false);
                    _telegraphLine = lineObj.AddComponent<LineRenderer>();
                    _telegraphLine.useWorldSpace = true;
                    _telegraphLine.loop = true;
                    _telegraphLine.startWidth = 0.05f;
                    _telegraphLine.endWidth = 0.05f;
                    _telegraphLine.sortingOrder = 5;
                    _telegraphLine.enabled = false;
                }
            }

            if (_telegraphLine != null && (_telegraphLine.sharedMaterial == null || _telegraphLine.sharedMaterial.shader == null || _telegraphLine.sharedMaterial.shader.name == "Hidden/InternalErrorShader"))
            {
#if UNITY_EDITOR
                var mat = UnityEditor.AssetDatabase.LoadAssetAtPath<Material>("Assets/Art/Materials/SpecterTelegraphLine.mat");
                if (mat != null)
                {
                    _telegraphLine.sharedMaterial = mat;
                }
                else
#endif
                {
                    var shader = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default") ?? Shader.Find("Sprites/Default");
                    if (shader != null)
                    {
                        _telegraphLine.material = new Material(shader);
                    }
                }
            }
        }

        private void CacheDependencies()
        {
            if (_controller == null) _controller = GetComponent<SpecterAIController>();
            if (_spriteRenderer == null) _spriteRenderer = GetComponentInChildren<SpriteRenderer>();
            if (_animator == null && _spriteRenderer != null) _animator = _spriteRenderer.GetComponent<Animator>();
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            CacheDependencies();
        }
#endif
    }
}
