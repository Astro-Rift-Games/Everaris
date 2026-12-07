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

    private readonly HashSet<string> _triggeredProfileIds = new();
    private Collider2D _collider;
    private readonly ContactFilter2D _contactFilter = new ContactFilter2D().NoFilter();
    private readonly List<Collider2D> _overlapBuffer = new(8);

    public string ZoneId
    {
        get => _zoneId;
        set => _zoneId = value;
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
        if (!ActiveTriggers.Contains(this))
        {
            ActiveTriggers.Add(this);
        }
    }

    private void OnDisable()
    {
        ActiveTriggers.Remove(this);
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
        if (_collider == null) _collider = GetComponent<Collider2D>();
        if (_collider == null) return;

        int count = _collider.Overlap(_contactFilter, _overlapBuffer);
        for (int i = 0; i < count; i++)
        {
            var other = _overlapBuffer[i];
            if (other == null) continue;
            var player = other.GetComponentInParent<PlayerCharacter>();
            if (player != null)
            {
                TryTriggerExploration(player);
            }
        }
        _overlapBuffer.Clear();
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
        if (_collider.OverlapPoint(playerPos) || _collider.bounds.Contains(playerPos))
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
        return _collider.OverlapPoint(worldPosition) || _collider.bounds.Contains(worldPosition);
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

        _triggeredProfileIds.Add(profileIdStr);

        var ledger = participant.GetComponent<PlayerMissionContributionLedger>();
        if (ledger != null)
        {
            ledger.RecordContribution(
                ObjectiveFamily.Exploracion,
                1,
                null,
                _zoneId,
                isCompanionContribution: false);
        }

        // Exploration is individual in Duo (Doc 12 8.2): no companion credit.
        return true;
    }
}
