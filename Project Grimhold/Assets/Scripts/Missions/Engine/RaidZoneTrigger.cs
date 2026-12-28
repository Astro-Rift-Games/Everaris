using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// Trigger volume that fires an authoritative ObjectiveFamily.Exploracion contribution
/// when a player character enters the zone.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Collider2D))]
public sealed class RaidZoneTrigger : MonoBehaviour
{
    private static readonly List<RaidZoneTrigger> ActiveTriggers = new();
    public static IReadOnlyList<RaidZoneTrigger> AllActiveTriggers => ActiveTriggers;

    [SerializeField, Tooltip("Unique identifier for this room or zone matching mission objectives.")]
    private string _zoneId = "Catacombs_Main";

    [SerializeField, Tooltip("Optional POI type identifier (e.g., 'POI_CUSTODIOS', 'POI_OSARIO') credited once per type for CON_C_006 / CON_C_003.")]
    private string _poiTypeId;

    [SerializeField, Tooltip("When true, this trigger only awards exploration credit while the player is on the required elevation band.")]
    private bool _filterByElevationBand;

    [SerializeField, Tooltip("Required elevation band when elevation filtering is enabled.")]
    private ElevationBand _requiredElevationBand = ElevationBand.Base;

    private readonly HashSet<string> _triggeredProfileIds = new();
    /// <summary>Minimum seconds between authoritative overlap polls (credit is not latency sensitive).</summary>
    internal const float PollIntervalSeconds = 0.25f;
    private const string PlayerLayerName = "Character";

    private Collider2D _collider;
    private ContactFilter2D _contactFilter;
    private bool _contactFilterReady;
    private readonly List<Collider2D> _overlapBuffer = new(8);
    private readonly List<PlayerCharacter> _playerBuffer = new(4);
    private NetworkRunner _runner;
    private float _nextPollTime = float.NegativeInfinity;

    public string ZoneId
    {
        get => _zoneId;
        set => _zoneId = value;
    }

    public string PoiTypeId
    {
        get => _poiTypeId;
        set => _poiTypeId = value;
    }

    private void Reset()
    {
        _collider = GetComponent<Collider2D>();
        if (_collider != null)
        {
            _collider.isTrigger = true;
        }
    }

    private void Awake()
    {
        _collider = GetComponent<Collider2D>();
        if (_collider != null)
        {
            _collider.isTrigger = true;
        }
    }

    private void OnEnable()
    {
        Register();
    }

    private void OnDisable()
    {
        Unregister();
    }

    internal void Register()
    {
        if (!ActiveTriggers.Contains(this))
        {
            ActiveTriggers.Add(this);
        }
    }

    internal void Unregister()
    {
        ActiveTriggers.Remove(this);
    }

    /// <summary>
    /// Exploration credit is committed by State Authority only, so only the peer that runs the
    /// authoritative simulation needs to poll the physics scene.
    /// </summary>
    internal bool CanAwardCredit()
    {
        if (_runner == null || !_runner.IsRunning)
        {
            _runner = NetworkRunner.GetRunnerForGameObject(gameObject);
        }

        return _runner != null && _runner.IsRunning && _runner.IsServer;
    }

    internal bool IsPollDue(float now)
    {
        if (now < _nextPollTime)
        {
            return false;
        }

        _nextPollTime = now + PollIntervalSeconds;
        return true;
    }

    /// <summary>
    /// Collects the distinct <see cref="PlayerCharacter"/>s whose colliders overlap this volume.
    /// Only the player layer is queried, so walls, props and projectiles never reach the component lookup.
    /// </summary>
    internal int CollectOverlappingPlayers(List<PlayerCharacter> results)
    {
        results.Clear();
        if (_collider == null) _collider = GetComponent<Collider2D>();
        if (_collider == null) return 0;

        EnsureContactFilter();
        int count = _collider.Overlap(_contactFilter, _overlapBuffer);
        for (int i = 0; i < count; i++)
        {
            Collider2D other = _overlapBuffer[i];
            if (other == null) continue;

            PlayerCharacter player = other.GetComponentInParent<PlayerCharacter>();
            if (player != null && !results.Contains(player))
            {
                results.Add(player);
            }
        }

        _overlapBuffer.Clear();
        return results.Count;
    }

    private void EnsureContactFilter()
    {
        if (_contactFilterReady) return;

        _contactFilter = new ContactFilter2D
        {
            useTriggers = true,
            useLayerMask = true,
            layerMask = LayerMask.GetMask(PlayerLayerName)
        };
        _contactFilterReady = true;
    }

    private void Start()
    {
        EvaluateOverlappingPlayers();
    }

    private void FixedUpdate()
    {
        if (_triggeredProfileIds.Count >= RaidSessionRules.MaxParticipants)
        {
            return;
        }

        // Credit is committed by State Authority only; other peers must not scan the physics scene.
        // Throttle first so the runner lookup also runs at most once per poll interval.
        if (!IsPollDue(Time.fixedTime) || !CanAwardCredit())
        {
            return;
        }

        EvaluateOverlappingPlayers();
    }

    private void OnTriggerEnter2D(Collider2D other)
    {
        if (other == null) return;
        var player = other.GetComponentInParent<PlayerCharacter>();
        if (player == null) return;

        TryTriggerExploration(player);
    }

    /// <summary>
    /// Statically and spatially evaluates all colliders currently overlapping this trigger.
    /// Fulfills acceptance criteria for players already standing inside the zone volume.
    /// </summary>
    public void EvaluateOverlappingPlayers()
    {
        int count = CollectOverlappingPlayers(_playerBuffer);
        for (int i = 0; i < count; i++)
        {
            TryTriggerExploration(_playerBuffer[i]);
        }

        _playerBuffer.Clear();
    }

    /// <summary>
    /// Checks whether the specified player is spatially inside this trigger volume.
    /// </summary>
    public bool IsPlayerInside(PlayerCharacter player)
    {
        if (player == null) return false;
        if (_collider == null) _collider = GetComponent<Collider2D>();
        if (_collider == null) return false;

        Vector2 playerPos = player.transform.position;
        if (ContainsPoint(playerPos))
        {
            return true;
        }

        var playerColliders = player.GetComponentsInChildren<Collider2D>();
        for (int i = 0; i < playerColliders.Length; i++)
        {
            if (playerColliders[i] != null && _collider.IsTouching(playerColliders[i]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Triggers exploration credit if the player is currently inside the volume.
    /// </summary>
    public bool TryTriggerExplorationIfInside(PlayerCharacter player)
    {
        if (player == null) return false;
        if (IsPlayerInside(player))
        {
            return TryTriggerExploration(player);
        }
        return false;
    }

    /// <summary>
    /// Statically evaluates all active zone triggers for a given player character.
    /// </summary>
    public static void EvaluateAllForPlayer(PlayerCharacter player)
    {
        if (player == null) return;
        for (int i = 0; i < ActiveTriggers.Count; i++)
        {
            ActiveTriggers[i].TryTriggerExplorationIfInside(player);
        }
    }

    /// <summary>
    /// Checks whether the given world position falls inside this trigger volume.
    /// </summary>
    public bool ContainsPoint(Vector2 worldPosition)
    {
        if (_collider == null) _collider = GetComponent<Collider2D>();
        if (_collider == null) return false;

        // Box volumes (the authored zone shape) are tested analytically in local space so rotation,
        // scale and offset are exact without depending on physics transform sync.
        if (_collider is BoxCollider2D box)
        {
            Vector2 local = transform.InverseTransformPoint(
                new Vector3(worldPosition.x, worldPosition.y, transform.position.z));
            Vector2 delta = local - box.offset;
            Vector2 half = box.size * 0.5f;
            return Mathf.Abs(delta.x) <= half.x && Mathf.Abs(delta.y) <= half.y;
        }

        // Other shapes rely on the collider's own geometry; AABB bounds would over-include their corners.
        Physics2D.SyncTransforms();
        return _collider.OverlapPoint(worldPosition);
    }

    /// <summary>
    /// Statically resolves the first active zone identifier containing <paramref name="worldPosition"/>.
    /// </summary>
    public static bool TryResolveZoneIdAt(Vector2 worldPosition, out string zoneId)
    {
        for (int i = 0; i < ActiveTriggers.Count; i++)
        {
            RaidZoneTrigger trigger = ActiveTriggers[i];
            if (trigger == null || string.IsNullOrEmpty(trigger._zoneId)) continue;
            if (trigger.ContainsPoint(worldPosition))
            {
                zoneId = trigger._zoneId;
                return true;
            }
        }

        zoneId = string.Empty;
        return false;
    }

    public bool TryTriggerExploration(PlayerCharacter player)
    {
        if (player == null) return false;

        var link = player.GetComponent<RaidAvatarParticipantLink>();
        if (link == null || !link.TryResolveParticipant(out var participant) || participant == null)
        {
            return false;
        }

        // Host/State Authority checks
        if (!participant.HasStateAuthority)
        {
            return false;
        }

        string profileIdStr = participant.ProfileId.Value;
        if (string.IsNullOrEmpty(profileIdStr) || _triggeredProfileIds.Contains(profileIdStr))
        {
            return false;
        }

        ElevationBand? playerBand = player.TryGetComponent(out IElevationProvider elevation)
            ? elevation.EffectiveBand
            : (ElevationBand?)null;

        if (_filterByElevationBand && (!playerBand.HasValue || playerBand.Value != _requiredElevationBand))
        {
            return false;
        }

        _triggeredProfileIds.Add(profileIdStr);

        var ledger = participant.GetComponent<PlayerMissionContributionLedger>();
        if (ledger != null)
        {
            ledger.RecordContribution(
                ObjectiveFamily.Exploracion,
                1,
                null,
                _zoneId,
                isCompanionContribution: false,
                elevationBand: playerBand);

            if (!string.IsNullOrWhiteSpace(_poiTypeId))
            {
                ledger.RecordContribution(
                    ObjectiveFamily.Exploracion,
                    1,
                    "poi",
                    _zoneId,
                    isCompanionContribution: false,
                    elevationBand: playerBand,
                    uniqueKey: _poiTypeId);
            }
        }

        // Exploration is individual in Duo (Doc 12 8.2): no companion credit.
        return true;
    }
}
