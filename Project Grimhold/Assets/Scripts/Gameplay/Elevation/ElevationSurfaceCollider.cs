using UnityEngine;

/// <summary>
/// Level Design authoring tag (Doc 24 §2, TASK-352) attached to a Tilemap or collider root to assign
/// its floor and elevation band (Z-1, Z0, Z+1) or mark full-height structural walls spanning all bands.
/// Automatically registers all child colliders in <see cref="ElevationColliderRegistry"/> with zero hot-path GetComponent.
/// </summary>
[DisallowMultipleComponent]
public sealed class ElevationSurfaceCollider : MonoBehaviour
{
    [SerializeField] private byte _floorIndex;
    [SerializeField] private ElevationBand _band = ElevationBand.Base;
    [SerializeField] private bool _spansAllBands;
    [SerializeField] private bool _includeChildColliders = true;

    private Collider2D[] _registeredColliders;

    public byte FloorIndex => _floorIndex;
    public ElevationBand Band => _band;
    public bool SpansAllBands => _spansAllBands;
    public ElevationSurfaceInfo SurfaceInfo => new ElevationSurfaceInfo(_floorIndex, _band, _spansAllBands);

    public void Configure(byte floorIndex, ElevationBand band, bool spansAllBands = false, bool includeChildColliders = true)
    {
        UnregisterAll();
        _floorIndex = floorIndex;
        _band = ElevationMath.ClampBand((int)band);
        _spansAllBands = spansAllBands;
        _includeChildColliders = includeChildColliders;
        if (isActiveAndEnabled)
        {
            RegisterAll();
        }
    }

    private void OnEnable()
    {
        RegisterAll();
    }

    private void OnDisable()
    {
        UnregisterAll();
    }

    private void OnDestroy()
    {
        UnregisterAll();
    }

    public void RefreshRegistration()
    {
        UnregisterAll();
        if (isActiveAndEnabled)
        {
            RegisterAll();
        }
    }

    private void RegisterAll()
    {
        _registeredColliders = _includeChildColliders
            ? GetComponentsInChildren<Collider2D>(true)
            : GetComponents<Collider2D>();

        ElevationSurfaceInfo info = SurfaceInfo;
        for (int i = 0; i < _registeredColliders.Length; i++)
        {
            ElevationColliderRegistry.Active.Register(_registeredColliders[i], in info);
        }
    }

    private void UnregisterAll()
    {
        if (_registeredColliders == null)
        {
            return;
        }

        for (int i = 0; i < _registeredColliders.Length; i++)
        {
            ElevationColliderRegistry.Active.Unregister(_registeredColliders[i]);
        }

        _registeredColliders = null;
    }
}
