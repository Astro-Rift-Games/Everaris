using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Typed runtime audio cues for unified enemy Wwise events (avoids string keys in hot paths).
/// </summary>
public enum EnemyAudioCue
{
    None = 0,
    Step = 1,
    Attack = 2,
    DamageTaken = 3,
    DamageImmune = 4,
    Death = 5
}

[Serializable]
public struct WwiseEnemyAudioEntry
{
    public string Key;
    public AK.Wwise.Event WwiseEvent;
    [Tooltip("Used when WwiseEvent is unassigned or invalid (computed via WwiseIdHash).")]
    public string FallbackEventName;

    public uint ResolveEventId() =>
        WwiseEvent != null && WwiseEvent.IsValid()
            ? WwiseEvent.Id
            : WwiseIdHash.Compute(FallbackEventName);
}

[CreateAssetMenu(fileName = "EnemyAudioConfig", menuName = "Grimhold/Audio/Enemy Audio Config")]
public class EnemyAudioConfig : EntityAudioConfig
{
    [Header("Wwise Unified Enemy Type")]
    [Tooltip("Switch value in the Wwise 'EnemyType' Switch Group (skeleton, slime, specter). When set, routes to unified Enemy_* events.")]
    [SerializeField] private EnemyAudioType _enemyType = EnemyAudioType.None;

    [Header("Wwise Event Overrides (Optional)")]
    [SerializeField] private List<WwiseEnemyAudioEntry> _wwiseEntries = new();

    private Dictionary<string, uint> _wwiseEventDictionary;

    public EnemyAudioType EnemyType => _enemyType;

    public uint EnemyTypeSwitchId => WwiseIdHash.GetEnemyTypeSwitchId(_enemyType);

    protected override void OnEnable()
    {
        base.OnEnable();
        InitializeWwiseDictionary();
    }

#if UNITY_EDITOR
    protected override void OnValidate()
    {
        base.OnValidate();
        InitializeWwiseDictionary();
    }
#endif

    public bool TryResolveUnifiedEvent(EnemyAudioCue cue, out uint eventId, out uint enemyTypeSwitchId)
    {
        enemyTypeSwitchId = EnemyTypeSwitchId;
        if (enemyTypeSwitchId == WwiseIdHash.InvalidId)
        {
            eventId = WwiseIdHash.InvalidId;
            return false;
        }

        eventId = cue switch
        {
            EnemyAudioCue.Step => WwiseIdHash.EnemyStepEventId,
            EnemyAudioCue.Attack => WwiseIdHash.EnemyAttackEventId,
            EnemyAudioCue.DamageTaken => WwiseIdHash.EnemyDamageTakenEventId,
            EnemyAudioCue.DamageImmune => WwiseIdHash.EnemyDamageImmuneEventId,
            EnemyAudioCue.Death => WwiseIdHash.EnemyDeathEventId,
            _ => WwiseIdHash.InvalidId
        };

        return eventId != WwiseIdHash.InvalidId;
    }

    public bool TryGetWwiseEventId(string key, out uint eventId)
    {
        if (_wwiseEventDictionary == null)
        {
            InitializeWwiseDictionary();
        }

        return _wwiseEventDictionary.TryGetValue(key, out eventId);
    }

    private void InitializeWwiseDictionary()
    {
        _wwiseEventDictionary = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < _wwiseEntries.Count; i++)
        {
            WwiseEnemyAudioEntry entry = _wwiseEntries[i];
            if (string.IsNullOrEmpty(entry.Key))
            {
                continue;
            }

            uint id = entry.ResolveEventId();
            if (id == WwiseIdHash.InvalidId || _wwiseEventDictionary.ContainsKey(entry.Key))
            {
                continue;
            }

            _wwiseEventDictionary.Add(entry.Key, id);
        }
    }
}
