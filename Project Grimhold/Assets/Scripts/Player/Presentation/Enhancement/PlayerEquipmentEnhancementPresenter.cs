using UnityEngine;

/// <summary>
/// Shows what the equipped gear carries on the avatar of every peer (presentation only): an element rim and aura for an imbuing,
/// a sweeping shine for the weapon grade, glints in the gem colors for socketed gems and a rim per armor level. It reads the
/// replicated unit records through <see cref="IEquipmentEnhancementSource"/> and draws an additive overlay renderer that mirrors
/// the renderer another presenter drives, so it never writes a base renderer, its material or its color (hit flash swaps the
/// base material; <c>EntityVisibilityPresenter</c> fades the colors). Looks are rebuilt only when the equipment revision, the
/// active Weapon Set or the readability of the replicated state changes. Runs after the weapon and armor presenters, which copy
/// their sprites in their own LateUpdate.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(OverlayExecutionOrder)]
public sealed class PlayerEquipmentEnhancementPresenter : MonoBehaviour
{
    // The armor presenter runs at FreeAimExecutionOrder + 100; the overlay must mirror what it has just copied.
    internal const int OverlayExecutionOrder = PlayerWeaponPresenter.FreeAimExecutionOrder + 200;

    private static readonly int RimColorId = Shader.PropertyToID("_RimColor");
    private static readonly int RimIntensityId = Shader.PropertyToID("_RimIntensity");
    private static readonly int ShineIntensityId = Shader.PropertyToID("_ShineIntensity");
    private static readonly int ShinePeriodId = Shader.PropertyToID("_ShinePeriod");
    private static readonly int GlintCountId = Shader.PropertyToID("_GlintCount");
    private static readonly int GlintRateId = Shader.PropertyToID("_GlintRate");
    private static readonly int[] GemColorIds =
    {
        Shader.PropertyToID("_GemColor0"), Shader.PropertyToID("_GemColor1"), Shader.PropertyToID("_GemColor2"),
        Shader.PropertyToID("_GemColor3"), Shader.PropertyToID("_GemColor4")
    };

    [Tooltip("Raid equipment controller of this player; its replicated unit records are the only input.")]
    [SerializeField] private PlayerWeaponEquipmentNetworkController _equipmentSource;
    [SerializeField] private EquipmentEnhancementProfile _profile;
    [SerializeField] private EquipmentEnhancementTarget[] _targets;

    // Created on first use: Unity forbids creating a property block in a MonoBehaviour field initializer.
    private MaterialPropertyBlock _block;
    private IEquipmentEnhancementSource _source;
    private bool _hasBoundSource;
    private bool _hasPresentedState;
    private bool _lastReadable;
    private int _lastRevision;
    private WeaponSetSlot _lastActiveSet;
    private bool _reportedDecodeFailure;

    /// <summary>How many times the looks were rebuilt from the replicated equipment; changes only when the equipment changes.</summary>
    internal int RebuildCount { get; private set; }

    /// <summary>Binds the equipment view (which also owns the catalog its records decode with) and the profile, bypassing the serialized references.</summary>
    internal void Configure(IEquipmentEnhancementSource source, EquipmentEnhancementProfile profile,
        EquipmentEnhancementTarget[] targets)
    {
        _source = source ?? throw new System.ArgumentNullException(nameof(source));
        _hasBoundSource = true;
        _profile = profile;
        _targets = targets ?? System.Array.Empty<EquipmentEnhancementTarget>();
        _hasPresentedState = false;
    }

    private void Awake()
    {
        if (!_hasBoundSource && _equipmentSource != null)
        {
            _source = new NetworkEquipmentEnhancementSource(_equipmentSource);
        }
    }

    private void OnEnable() => _hasPresentedState = false;

    private void OnDisable()
    {
        // A disabled presenter leaves no overlay or aura behind.
        if (_targets == null) return;
        for (int index = 0; index < _targets.Length; index++)
        {
            Hide(_targets[index]);
        }
    }

    private void LateUpdate() => PresentFrame();

    /// <summary>Rebuilds the looks when the equipment changed, then mirrors every overlay from its base renderer.</summary>
    internal void PresentFrame()
    {
        if (_source == null || _targets == null)
        {
            return;
        }

        bool readable = _source.IsReadable;
        int revision = readable ? _source.ObservedEquipmentRevision : 0;
        WeaponSetSlot activeSet = readable ? _source.ActiveWeaponSetSlot : WeaponSetSlot.None;
        if (!_hasPresentedState || readable != _lastReadable || revision != _lastRevision || activeSet != _lastActiveSet)
        {
            _hasPresentedState = true;
            _lastReadable = readable;
            _lastRevision = revision;
            _lastActiveSet = activeSet;
            Rebuild(readable, activeSet);
        }

        for (int index = 0; index < _targets.Length; index++)
        {
            Mirror(_targets[index]);
        }
    }

    private void Rebuild(bool readable, WeaponSetSlot activeSet)
    {
        RebuildCount++;
        bool failed = false;
        for (int index = 0; index < _targets.Length; index++)
        {
            EquipmentEnhancementTarget target = _targets[index];
            if (target == null) continue;
            EquipmentEnhancementLook look = readable ? ResolveLook(target, activeSet, ref failed) : EquipmentEnhancementLook.None;
            target.Look = look;
            ApplyLook(target, look);
        }

        // One report per run of failures, not one per revision: a bad record would otherwise log on every change.
        if (!failed) _reportedDecodeFailure = false;
    }

    private EquipmentEnhancementLook ResolveLook(EquipmentEnhancementTarget target, WeaponSetSlot activeSet, ref bool failed)
    {
        EquipmentSlot slot = SlotOf(target.Kind, activeSet);
        if (slot == EquipmentSlot.None || !_source.TryGetSlotDefinition(slot, out LootDefinition definition) ||
            !_source.TryGetSlotRecord(slot, out EquipmentUnitNetworkData record))
        {
            return EquipmentEnhancementLook.None;
        }

        if (!EquipmentEnhancementState.TryFrom(record, definition, _source.LootCatalog, out EquipmentEnhancementState state, out string error))
        {
            failed = true;
            if (!_reportedDecodeFailure)
            {
                _reportedDecodeFailure = true;
                Debug.LogError($"{nameof(PlayerEquipmentEnhancementPresenter)} cannot decode the {slot} record, so it shows no enhancement. {error}", this);
            }

            return EquipmentEnhancementLook.None;
        }

        return EquipmentEnhancementRules.Evaluate(state, _profile);
    }

    private static EquipmentSlot SlotOf(EquipmentEnhancementTargetKind kind, WeaponSetSlot activeSet) => kind switch
    {
        EquipmentEnhancementTargetKind.MainHand => EquipmentSlotRules.GetMainHandSlot(activeSet),
        EquipmentEnhancementTargetKind.OffHand => EquipmentSlotRules.GetOffHandSlot(activeSet),
        EquipmentEnhancementTargetKind.Helmet => EquipmentSlot.Helmet,
        EquipmentEnhancementTargetKind.Armor => EquipmentSlot.Armor,
        EquipmentEnhancementTargetKind.Gloves => EquipmentSlot.Gloves,
        EquipmentEnhancementTargetKind.Boots => EquipmentSlot.Boots,
        _ => EquipmentSlot.None
    };

    // Writes the per-piece shader values and the aura color; runs on rebuild only.
    private void ApplyLook(EquipmentEnhancementTarget target, EquipmentEnhancementLook look)
    {
        SpriteRenderer overlay = target.Overlay;
        if (overlay != null)
        {
            _block ??= new MaterialPropertyBlock();
            overlay.GetPropertyBlock(_block);
            _block.SetColor(RimColorId, look.RimColor);
            _block.SetFloat(RimIntensityId, look.RimIntensity);
            _block.SetFloat(ShineIntensityId, look.ShineIntensity);
            _block.SetFloat(ShinePeriodId, look.ShinePeriodSeconds);
            _block.SetFloat(GlintCountId, look.GlintCount);
            _block.SetFloat(GlintRateId, look.GlintRate);
            for (int gem = 0; gem < GemColorIds.Length; gem++)
            {
                _block.SetColor(GemColorIds[gem], look.GetGlintColor(gem));
            }

            overlay.SetPropertyBlock(_block);
        }

        ParticleSystem aura = target.Aura;
        if (aura != null && look.AuraEnabled)
        {
            ParticleSystem.MainModule main = aura.main;
            main.startColor = look.AuraColor;
        }
    }

    // Per frame: copy what the base shows right now, so the overlay can never lag an attack sprite swap.
    private void Mirror(EquipmentEnhancementTarget target)
    {
        if (target == null) return;
        SpriteRenderer baseRenderer = target.Base;
        SpriteRenderer overlay = target.Overlay;
        bool show = !target.Look.IsNone && baseRenderer != null && overlay != null && baseRenderer.enabled &&
            baseRenderer.sprite != null && baseRenderer.gameObject.activeInHierarchy;
        if (!show)
        {
            Hide(target);
            return;
        }

        overlay.enabled = true;
        if (overlay.sprite != baseRenderer.sprite) overlay.sprite = baseRenderer.sprite;
        overlay.flipX = baseRenderer.flipX;
        overlay.flipY = baseRenderer.flipY;
        overlay.sortingLayerID = baseRenderer.sortingLayerID;
        int order = EquipmentEnhancementSortingRule.ResolveOverlaySortingOrder(baseRenderer.sortingOrder);
        overlay.sortingOrder = order;

        ParticleSystem aura = target.Aura;
        if (aura == null) return;
        ParticleSystemRenderer auraRenderer = target.AuraRenderer;
        if (auraRenderer != null)
        {
            auraRenderer.sortingLayerID = baseRenderer.sortingLayerID;
            auraRenderer.sortingOrder = order;
        }

        SetAura(target, target.Look.AuraEnabled);
    }

    private static void Hide(EquipmentEnhancementTarget target)
    {
        if (target == null) return;
        if (target.Overlay != null && target.Overlay.enabled) target.Overlay.enabled = false;
        SetAura(target, false);
    }

    private static void SetAura(EquipmentEnhancementTarget target, bool active)
    {
        ParticleSystem aura = target.Aura;
        if (aura == null || target.AuraActive == active) return;
        target.AuraActive = active;
        if (active)
        {
            aura.Play(true);
        }
        else
        {
            aura.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }
    }
}
