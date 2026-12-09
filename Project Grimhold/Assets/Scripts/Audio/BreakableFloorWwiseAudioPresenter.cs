using UnityEngine;

/// <summary>
/// Presentation-layer Wwise presenter for <see cref="NetworkBreakableFloor"/> destructible floors.
/// Observes replicated <see cref="NetworkBreakableFloor.FloorState"/> and
/// <see cref="NetworkBreakableFloor.CurrentIntegrity"/> in LateUpdate and posts
/// <c>Destructible_Damage</c>, <c>Destructible_Warning</c>, and <c>Destructible_Break</c>
/// with the <c>DestructibleType</c> switch group.
/// </summary>
[DisallowMultipleComponent]
public sealed class BreakableFloorWwiseAudioPresenter : MonoBehaviour
{
    [Header("Dependencies")]
    [SerializeField] private NetworkBreakableFloor _floor;

    [Header("Wwise Configuration")]
    [Tooltip("Switch value in the Wwise 'DestructibleType' Switch Group.")]
    [SerializeField] private DestructibleAudioType _destructibleType = DestructibleAudioType.BreakableFloor;

    [Tooltip("Optional Wwise Picker override for Destructible_Damage. Falls back to precomputed numeric ID.")]
    [SerializeField] private AK.Wwise.Event _damageEvent;

    [Tooltip("Optional Wwise Picker override for Destructible_Warning. Falls back to precomputed numeric ID.")]
    [SerializeField] private AK.Wwise.Event _warningEvent;

    [Tooltip("Optional Wwise Picker override for Destructible_Break. Falls back to precomputed numeric ID.")]
    [SerializeField] private AK.Wwise.Event _breakEvent;

    private readonly BreakableFloorAudioObserver _observer = new();
    private IWwiseDestructibleAudioSink _sinkOverride;

    public DestructibleAudioType DestructibleType => _destructibleType;

    private IWwiseDestructibleAudioSink ActiveSink => _sinkOverride ?? WwiseDestructibleAudioSink.Instance;

    internal void SetSinkOverride(IWwiseDestructibleAudioSink sink) => _sinkOverride = sink;

    private void Awake() => CacheDependencies();

    private void OnEnable()
    {
        CacheDependencies();
        _observer.Reset();
        ObserveReplicatedState();
    }

    private void OnDisable()
    {
        _observer.Reset();
    }

    private void LateUpdate()
    {
        ObserveReplicatedState();
    }

    private void ObserveReplicatedState()
    {
        if (_floor == null)
        {
            return;
        }

        bool isReadable = _floor.Object != null && _floor.Object.IsValid;
        StepObservation(
            isReadable,
            isReadable ? _floor.FloorState : BreakableFloorState.Inactive,
            isReadable ? _floor.CurrentIntegrity : 0);
    }

    internal void StepObservation(bool isValid, BreakableFloorState state, int currentIntegrity)
    {
        DestructibleAudioCue cue = _observer.Observe(isValid, state, currentIntegrity);
        if (cue == DestructibleAudioCue.None)
        {
            return;
        }

        uint switchId = WwiseIdHash.GetDestructibleTypeSwitchId(_destructibleType);
        if (switchId == WwiseIdHash.InvalidId)
        {
            return;
        }

        IWwiseDestructibleAudioSink sink = ActiveSink;
        if (sink == null)
        {
            return;
        }

        if (cue == DestructibleAudioCue.Break)
        {
            uint breakEventId = ResolveEventId(_breakEvent, WwiseIdHash.DestructibleBreakEventId);
            sink.PostDestructibleDetachedEvent(breakEventId, WwiseIdHash.DestructibleTypeSwitchGroupId, switchId, transform.position);
        }
        else if (cue == DestructibleAudioCue.Warning)
        {
            uint warningEventId = ResolveEventId(_warningEvent, WwiseIdHash.DestructibleWarningEventId);
            sink.PostDestructibleEvent(warningEventId, WwiseIdHash.DestructibleTypeSwitchGroupId, switchId, gameObject);
        }
        else if (cue == DestructibleAudioCue.Damage)
        {
            uint damageEventId = ResolveEventId(_damageEvent, WwiseIdHash.DestructibleDamageEventId);
            sink.PostDestructibleEvent(damageEventId, WwiseIdHash.DestructibleTypeSwitchGroupId, switchId, gameObject);
        }
    }

    private static uint ResolveEventId(AK.Wwise.Event configured, uint fallbackId) =>
        configured != null && configured.IsValid() ? configured.Id : fallbackId;

    private void CacheDependencies()
    {
        if (_floor == null)
        {
            _floor = GetComponent<NetworkBreakableFloor>() ?? GetComponentInParent<NetworkBreakableFloor>();
        }
    }

#if UNITY_EDITOR
    private void OnValidate() => CacheDependencies();
#endif
}
