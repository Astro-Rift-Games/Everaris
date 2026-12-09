/// <summary>
/// Presentation-layer audio cues for destructible world objects (crates, jars, breakable floors).
/// </summary>
public enum DestructibleAudioCue
{
    None = 0,
    Damage = 1,
    Warning = 2,
    Break = 3
}

/// <summary>
/// Pure observer of a <see cref="BreakableObject"/>'s replicated health and destruction state.
/// First valid sample seeds the baseline silently (spawn, late join, Host Migration restore).
/// </summary>
public sealed class DestructibleAudioObserver
{
    private bool _hasBaseline;
    private float _lastHealth;
    private bool _wasDestroyed;

    public bool IsSeeded => _hasBaseline;

    public void Reset()
    {
        _hasBaseline = false;
        _lastHealth = 0f;
        _wasDestroyed = false;
    }

    public DestructibleAudioCue Observe(bool isValid, float health, bool isDestroyed)
    {
        if (!isValid)
        {
            return DestructibleAudioCue.None;
        }

        if (!_hasBaseline)
        {
            _hasBaseline = true;
            _lastHealth = health;
            _wasDestroyed = isDestroyed;
            return DestructibleAudioCue.None;
        }

        if (isDestroyed)
        {
            bool brokeNow = !_wasDestroyed;
            _wasDestroyed = true;
            _lastHealth = health;
            return brokeNow ? DestructibleAudioCue.Break : DestructibleAudioCue.None;
        }

        if (_wasDestroyed)
        {
            _wasDestroyed = false;
            _lastHealth = health;
            return DestructibleAudioCue.None;
        }

        bool tookDamage = health < _lastHealth && health > 0f;
        _lastHealth = health;
        return tookDamage ? DestructibleAudioCue.Damage : DestructibleAudioCue.None;
    }
}

/// <summary>
/// Pure observer of a <see cref="NetworkBreakableFloor"/>'s replicated integrity and state.
/// First valid sample seeds the baseline silently (spawn, late join, Host Migration restore).
/// </summary>
public sealed class BreakableFloorAudioObserver
{
    private bool _hasBaseline;
    private BreakableFloorState _lastState;
    private int _lastIntegrity;

    public bool IsSeeded => _hasBaseline;

    public void Reset()
    {
        _hasBaseline = false;
        _lastState = BreakableFloorState.Inactive;
        _lastIntegrity = 0;
    }

    public DestructibleAudioCue Observe(bool isValid, BreakableFloorState state, int currentIntegrity)
    {
        if (!isValid)
        {
            return DestructibleAudioCue.None;
        }

        if (!_hasBaseline)
        {
            _hasBaseline = true;
            _lastState = state;
            _lastIntegrity = currentIntegrity;
            return DestructibleAudioCue.None;
        }

        BreakableFloorState previousState = _lastState;
        int previousIntegrity = _lastIntegrity;
        _lastState = state;
        _lastIntegrity = currentIntegrity;

        if (state == BreakableFloorState.Broken)
        {
            return previousState != BreakableFloorState.Broken
                ? DestructibleAudioCue.Break
                : DestructibleAudioCue.None;
        }

        if (state == BreakableFloorState.Warning && previousState != BreakableFloorState.Warning)
        {
            return DestructibleAudioCue.Warning;
        }

        if (state == BreakableFloorState.Intact &&
            previousState == BreakableFloorState.Intact &&
            currentIntegrity < previousIntegrity)
        {
            return DestructibleAudioCue.Damage;
        }

        return DestructibleAudioCue.None;
    }
}
