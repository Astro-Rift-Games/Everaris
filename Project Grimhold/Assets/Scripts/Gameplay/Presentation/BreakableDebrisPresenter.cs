using ProjectGrimhold.Gameplay.Visibility;
using UnityEngine;

/// <summary>
/// Local, visual-only debris of a broken breakable. When <see cref="BreakableDestructionPresenter"/> reports
/// that a break this peer watched has played to its end, the static debris image (the last frame of the
/// shards renderer) is replaced by individual piece sprites laid out at exactly the same pixels. From then
/// on characters walking through the pieces push them (see <see cref="BreakableDebrisSimulation"/>); a piece
/// that has travelled far enough fades and disappears for good, untouched pieces stay.
/// <para>
/// It is presentation only: no networked state, no RPC, nothing on the Fusion tick, no colliders, bodies or
/// layers. Each peer simulates its own pieces from the characters it sees, so piece positions differ
/// between players. Gameplay never reads it. Characters are read with a non-allocating
/// <see cref="Physics2D"/> overlap query over the solid (non-trigger) bodies on the pusher layers.
/// </para>
/// </summary>
[DisallowMultipleComponent]
public sealed class BreakableDebrisPresenter : MonoBehaviour
{
    // Worst realistic number of moving bodies near one pile of debris, idle mobs included. The overlap query
    // returns bodies in no useful order, so the buffer must be larger than the crowd instead of ranking it.
    private const int MaxBodies = 32;
    // The simulation never advances by more than this in one frame, so a hitch cannot teleport pieces.
    private const float MaxStep = 0.05f;
    private const string PieceNamePrefix = "DebrisPiece";

    [SerializeField, Tooltip("Static shards renderer: its last frame is the image the pieces replace, and the pieces copy its sorting and material.")]
    private SpriteRenderer _shardsRenderer;
    [SerializeField, Tooltip("One sprite per loose piece, cut from a texture that has the same pixels as the static shards image.")]
    private Sprite[] _pieceSprites;
    [SerializeField, Tooltip("Optional fog source: pieces fade and hide with the entity like the static shards.")]
    private EntityVisibilityPresenter _visibility;
    [SerializeField, Tooltip("Layers of the characters that push pieces: Character (7) and Enemies (10).")]
    private LayerMask _pusherLayers = (1 << 7) | (1 << 10);
    [SerializeField, Tooltip("World units added around the pieces when looking for characters.")]
    private float _queryMargin = 0.5f;
    [SerializeField] private BreakableDebrisTuning _tuning = BreakableDebrisTuning.Default;

    private readonly BreakableDebrisPusher[] _pushers = new BreakableDebrisPusher[MaxBodies];
    private readonly Collider2D[] _hits = new Collider2D[MaxBodies];
    private readonly Collider2D[] _trackedColliders = new Collider2D[MaxBodies];
    private readonly EntityVisibilityPresenter[] _trackedVisibility = new EntityVisibilityPresenter[MaxBodies];
    private readonly Vector2[] _trackedPositions = new Vector2[MaxBodies];
    private readonly bool[] _trackedSeen = new bool[MaxBodies];
    private readonly bool[] _trackedHidden = new bool[MaxBodies];
    private SpriteRenderer[] _pieceRenderers;
    private Transform[] _pieceTransforms;
    private Vector2[] _appliedPositions;
    private float[] _appliedRotations;
    private float[] _appliedAlphas;
    private BreakableDebrisSimulation _simulation;
    private ContactFilter2D _filter;
    private Color _baseColor = Color.white;
    private Quaternion _baseRotation = Quaternion.identity;
    private float _surfaceZ;
    private int _trackedCount;
    private bool _configurationValid;
    private bool _active;

    /// <summary>True from the hand-off until every piece has faded away or the presenter is cleared.</summary>
    public bool HasLivePieces => _active;

    public int PieceCount => _pieceRenderers != null ? _pieceRenderers.Length : 0;

    public SpriteRenderer GetPieceRenderer(int index) => _pieceRenderers[index];

    private void Awake()
    {
        _configurationValid = _shardsRenderer != null && _pieceSprites != null && _pieceSprites.Length > 0;
        if (_configurationValid)
        {
            foreach (Sprite sprite in _pieceSprites)
            {
                if (sprite == null)
                {
                    _configurationValid = false;
                    break;
                }
            }
        }

        if (!_configurationValid)
        {
            Debug.LogError($"{nameof(BreakableDebrisPresenter)} has invalid serialized configuration.", this);
            return;
        }

        _filter = new ContactFilter2D
        {
            useLayerMask = true,
            layerMask = _pusherLayers,
            // Only solid bodies: a character's trigger hitboxes sit away from its feet.
            useTriggers = false,
        };
        _baseColor = _shardsRenderer.color;
        CreatePieces();
        _simulation = new BreakableDebrisSimulation(_pieceRenderers.Length);
    }

    /// <summary>
    /// Replaces the static debris image (the shards renderer's current sprite) by the pieces, at rest on the
    /// same pixels. Returns false, leaving the static image in place, when it cannot.
    /// </summary>
    public bool Begin()
    {
        Sprite reference = _configurationValid ? _shardsRenderer.sprite : null;
        if (reference == null)
        {
            return false;
        }

        Clear();
        Transform surface = _shardsRenderer.transform;
        float pixelsPerUnit = reference.pixelsPerUnit;
        float worldScale = Mathf.Abs(surface.lossyScale.x);
        _surfaceZ = surface.position.z;
        // The pieces lie like the static image does, whatever the root's rotation; spin is relative to that.
        _baseRotation = surface.rotation;
        _simulation.Begin(_pieceRenderers.Length);
        for (int index = 0; index < _pieceRenderers.Length; index++)
        {
            Sprite sprite = _pieceSprites[index];
            _pieceRenderers[index].sprite = sprite;

            // The piece's centre texel measured from the static sprite's pivot: the pieces and the static image
            // share one canvas, so this puts every piece exactly on its own pixels.
            Vector2 local = (sprite.rect.center - reference.pivot) / pixelsPerUnit;
            Vector3 world = surface.TransformPoint(local.x, local.y, 0f);
            Vector2 size = sprite.rect.size;
            float radius = 0.25f * (size.x + size.y) / pixelsPerUnit * worldScale;
            _simulation.SetPiece(index, new Vector2(world.x, world.y), radius, 0f);
            _appliedPositions[index] = new Vector2(float.NaN, float.NaN);
            _appliedRotations[index] = float.NaN;
            _appliedAlphas[index] = float.NaN;
            _pieceRenderers[index].enabled = true;
        }

        _active = true;
        ApplyToRenderers(CurrentVisibility());
        return true;
    }

    /// <summary>Hides every piece and stops simulating. Safe to call at any time.</summary>
    public void Clear()
    {
        if (_pieceRenderers == null)
        {
            return;
        }

        for (int index = 0; index < _pieceRenderers.Length; index++)
        {
            if (_pieceRenderers[index] != null)
            {
                _pieceRenderers[index].enabled = false;
            }
        }

        _simulation.Clear();
        _active = false;
        _trackedCount = 0;
    }

    private void LateUpdate()
    {
        if (!_active)
        {
            return;
        }

        float frameTime = Time.deltaTime;
        if (!(frameTime > 0f))
        {
            return;
        }

        // Pusher speed uses the real frame time (a long frame must not inflate a slow walker's speed); only
        // the simulation step is clamped.
        float visibility = CurrentVisibility();
        int pusherCount = visibility > 0f ? GatherPushers(frameTime) : ForgetPushers();
        _simulation.Step(Mathf.Min(frameTime, MaxStep), _pushers, pusherCount, in _tuning);
        ApplyToRenderers(visibility);
        if (!_simulation.HasActivePieces)
        {
            Clear();
        }
    }

    private void OnDisable()
    {
        Clear();
    }

    private float CurrentVisibility() => _visibility != null ? _visibility.AppliedAlpha : 1f;

    private void CreatePieces()
    {
        int count = _pieceSprites.Length;
        _pieceRenderers = new SpriteRenderer[count];
        _pieceTransforms = new Transform[count];
        _appliedPositions = new Vector2[count];
        _appliedRotations = new float[count];
        _appliedAlphas = new float[count];
        for (int index = 0; index < count; index++)
        {
            var piece = new GameObject($"{PieceNamePrefix}{index}") { layer = _shardsRenderer.gameObject.layer };
            Transform pieceTransform = piece.transform;
            pieceTransform.SetParent(transform, false);
            SpriteRenderer renderer = piece.AddComponent<SpriteRenderer>();
            CopyRenderingSettings(_shardsRenderer, renderer);
            renderer.enabled = false;
            _pieceRenderers[index] = renderer;
            _pieceTransforms[index] = pieceTransform;
        }
    }

    // Pieces sort and light exactly like the static shards they replace.
    private static void CopyRenderingSettings(SpriteRenderer source, SpriteRenderer target)
    {
        target.sharedMaterial = source.sharedMaterial;
        target.sortingLayerID = source.sortingLayerID;
        target.sortingOrder = source.sortingOrder;
        target.rendererPriority = source.rendererPriority;
        target.renderingLayerMask = source.renderingLayerMask;
        target.spriteSortPoint = source.spriteSortPoint;
        target.maskInteraction = source.maskInteraction;
        target.shadowCastingMode = source.shadowCastingMode;
        target.receiveShadows = source.receiveShadows;
        target.lightProbeUsage = source.lightProbeUsage;
        target.reflectionProbeUsage = source.reflectionProbeUsage;
        target.motionVectorGenerationMode = source.motionVectorGenerationMode;
        target.drawMode = SpriteDrawMode.Simple;
        target.flipX = source.flipX;
        target.flipY = source.flipY;
    }

    private int ForgetPushers()
    {
        _trackedCount = 0;
        return 0;
    }

    // Looks for characters over the live pieces. A character's speed is its transform's movement since the
    // last frame, which is what the player sees (bodies are interpolated); a character seen for the first
    // time, or visible again after being hidden, has no speed yet. Only bodies that can move (they have a
    // Rigidbody2D) are tracked, and a character this client cannot see never pushes: that would reveal where
    // it is and where it heads. Idle bodies are tracked but not passed on.
    private int GatherPushers(float frameTime)
    {
        if (!_simulation.TryGetBounds(out Vector2 min, out Vector2 max))
        {
            return ForgetPushers();
        }

        Vector2 margin = new Vector2(_queryMargin, _queryMargin);
        int hitCount = Physics2D.OverlapBox((min + max) * 0.5f, (max - min) + margin * 2f, 0f, _filter, _hits);
        for (int slot = 0; slot < _trackedCount; slot++)
        {
            _trackedSeen[slot] = false;
        }

        float minimumSpeedSquared = _tuning.MinPusherSpeed * _tuning.MinPusherSpeed;
        int pusherCount = 0;
        for (int hit = 0; hit < hitCount; hit++)
        {
            Collider2D body = _hits[hit];
            if (body.attachedRigidbody == null)
            {
                continue;
            }

            Vector2 position = body.transform.TransformPoint(body.offset);
            int slot = FindTracked(body);
            bool isNew = slot < 0;
            if (isNew)
            {
                if (_trackedCount >= MaxBodies)
                {
                    continue;
                }

                slot = _trackedCount++;
                _trackedColliders[slot] = body;
                // Resolved once per tracked body, not per frame.
                _trackedVisibility[slot] = body.GetComponentInParent<EntityVisibilityPresenter>();
            }

            EntityVisibilityPresenter visibility = _trackedVisibility[slot];
            bool hidden = visibility != null && !(visibility.AppliedAlpha > 0f);
            Vector2 velocity = isNew || _trackedHidden[slot] ? Vector2.zero : (position - _trackedPositions[slot]) / frameTime;
            _trackedPositions[slot] = position;
            _trackedHidden[slot] = hidden;
            _trackedSeen[slot] = true;
            if (hidden || velocity.sqrMagnitude < minimumSpeedSquared)
            {
                continue;
            }

            _pushers[pusherCount++] = new BreakableDebrisPusher(position, body.bounds.extents, velocity);
        }

        // Bodies that left the area are forgotten; a returning one starts without speed again.
        int kept = 0;
        for (int slot = 0; slot < _trackedCount; slot++)
        {
            if (!_trackedSeen[slot])
            {
                continue;
            }

            _trackedColliders[kept] = _trackedColliders[slot];
            _trackedVisibility[kept] = _trackedVisibility[slot];
            _trackedPositions[kept] = _trackedPositions[slot];
            _trackedHidden[kept] = _trackedHidden[slot];
            _trackedSeen[kept] = true;
            kept++;
        }

        for (int slot = kept; slot < _trackedCount; slot++)
        {
            _trackedColliders[slot] = null;
            _trackedVisibility[slot] = null;
        }

        _trackedCount = kept;
        return pusherCount;
    }

    private int FindTracked(Collider2D body)
    {
        for (int slot = 0; slot < _trackedCount; slot++)
        {
            if (ReferenceEquals(_trackedColliders[slot], body))
            {
                return slot;
            }
        }

        return -1;
    }

    private void ApplyToRenderers(float visibility)
    {
        bool hidden = !(visibility > 0f);
        for (int index = 0; index < _pieceRenderers.Length; index++)
        {
            SpriteRenderer renderer = _pieceRenderers[index];
            if (_simulation.IsRemoved(index))
            {
                if (renderer.enabled)
                {
                    renderer.enabled = false;
                }

                continue;
            }

            Vector2 position = _simulation.GetPosition(index);
            float rotation = _simulation.GetRotation(index);
            if (position != _appliedPositions[index] || rotation != _appliedRotations[index])
            {
                _pieceTransforms[index].SetPositionAndRotation(
                    new Vector3(position.x, position.y, _surfaceZ), _baseRotation * Quaternion.Euler(0f, 0f, rotation));
                _appliedPositions[index] = position;
                _appliedRotations[index] = rotation;
            }

            float alpha = _simulation.GetAlpha(index) * Mathf.Clamp01(visibility);
            if (alpha != _appliedAlphas[index])
            {
                Color color = _baseColor;
                color.a *= alpha;
                renderer.color = color;
                _appliedAlphas[index] = alpha;
            }

            if (renderer.forceRenderingOff != hidden)
            {
                renderer.forceRenderingOff = hidden;
            }
        }
    }
}
