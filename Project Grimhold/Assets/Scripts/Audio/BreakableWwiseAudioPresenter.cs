using UnityEngine;

/// <summary>
/// Presentation-layer Wwise presenter for <see cref="BreakableObject"/> destructibles (crates, jars).
/// Observes replicated <see cref="BreakableObject.Health"/> and <see cref="BreakableObject.IsDestroyed"/>
/// in LateUpdate and posts <c>Destructible_Damage</c> / <c>Destructible_Break</c> with the
/// <c>DestructibleType</c> switch group (Option B: replaces <c>Attack_Hit_*</c> on breakables).
/// </summary>
[DisallowMultipleComponent]
public sealed class BreakableWwiseAudioPresenter : MonoBehaviour
{
    [Header("Dependencies")]
    [SerializeField] private BreakableObject _breakable;

    [Header("Wwise Configuration")]
    [Tooltip("Switch value in the Wwise 'DestructibleType' Switch Group (wood_crate, ceramic_jar, breakable_floor).")]
    [SerializeField] private DestructibleAudioType _destructibleType = DestructibleAudioType.WoodCrate;

    [Tooltip("Optional Wwise Picker override for Destructible_Damage. Falls back to precomputed numeric ID.")]
    [SerializeField] private AK.Wwise.Event _damageEvent;

    [Tooltip("Optional Wwise Picker override for Destructible_Break. Falls back to precomputed numeric ID.")]
    [SerializeField] private AK.Wwise.Event _breakEvent;

    private readonly DestructibleAudioObserver _observer = new();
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
        if (_breakable == null)
        {
            return;
        }

        bool isReadable = _breakable.Object != null && _breakable.Object.IsValid;
        StepObservation(isReadable, isReadable ? _breakable.Health : 0f, isReadable && _breakable.IsDestroyed);
    }

    internal void StepObservation(bool isValid, float health, bool isDestroyed)
    {
        DestructibleAudioCue cue = _observer.Observe(isValid, health, isDestroyed);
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
        if (_breakable == null)
        {
            _breakable = GetComponent<BreakableObject>() ?? GetComponentInParent<BreakableObject>();
        }
    }

#if UNITY_EDITOR
    private void OnValidate() => CacheDependencies();
#endif
}
