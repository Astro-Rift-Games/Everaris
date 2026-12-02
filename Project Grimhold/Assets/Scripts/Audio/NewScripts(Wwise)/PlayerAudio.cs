using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Presentation-layer Wwise bridge for player weapon equipment (and upcoming combat audio).
/// Observes replicated equipment state in LateUpdate so every client stays synchronized without extra RPCs,
/// using precomputed numeric Wwise IDs (no runtime string allocations).
/// </summary>
[DisallowMultipleComponent]
public sealed class PlayerAudio : MonoBehaviour, IWwiseWeaponAudioSink
{
    [Header("Dependencies")]
    [SerializeField] private PlayerWeaponEquipmentNetworkController _equipmentSource;

    [Header("Wwise Equip Events (Optional Overrides)")]
    [Tooltip("Optional Wwise Picker reference for Equip_Weapon_Main. Falls back to precomputed numeric ID when unassigned.")]
    [SerializeField] private AK.Wwise.Event _equipWeaponMainEvent;

    [Tooltip("Optional Wwise Picker reference for Equip_Weapon_Off. Falls back to precomputed numeric ID when unassigned.")]
    [SerializeField] private AK.Wwise.Event _equipWeaponOffEvent;

    private readonly WeaponEquipmentAudioObserver _equipmentObserver = new();
    private readonly Dictionary<LootDefinition, uint> _switchIdCache = new();
    private int _lastPolledRevision = int.MinValue;
    private IWwiseWeaponAudioSink _sinkOverride;

    private void Awake() => CacheDependencies();

    private void OnEnable()
    {
        CacheDependencies();
        ResetEquipmentObservation();
    }

    private void OnDisable()
    {
        ResetEquipmentObservation();
    }

    private void LateUpdate()
    {
        ObserveReplicatedEquipment();
    }

    /// <summary>Test seam for PlayMode/EditMode verification without native Wwise runtime.</summary>
    internal void SetSinkOverride(IWwiseWeaponAudioSink sink) => _sinkOverride = sink;

    /// <summary>Triggers one equipment observation pass using the active replicated equipment state.</summary>
    internal void ObserveReplicatedEquipment()
    {
        if (_equipmentSource == null)
        {
            return;
        }

        bool isReadable = _equipmentSource.Object != null && _equipmentSource.Object.IsValid;
        if (!isReadable)
        {
            return;
        }

        int revision = _equipmentSource.ObservedEquipmentRevision;
        if (_equipmentObserver.IsSeeded && revision == _lastPolledRevision)
        {
            return;
        }

        _lastPolledRevision = revision;

        WeaponSetSlot activeSet = _equipmentSource.ActiveWeaponSetSlot;
        uint mainSwitchId = ResolveActiveHandSwitchId(activeSet, offHand: false);
        uint offSwitchId = ResolveActiveHandSwitchId(activeSet, offHand: true);

        _equipmentObserver.Observe(true, revision, activeSet, mainSwitchId, offSwitchId, _sinkOverride ?? this);
    }

    public void SetWeaponSwitch(WeaponAudioHand hand, uint weaponSwitchId)
    {
        if (weaponSwitchId == WwiseIdHash.InvalidId || !AkUnitySoundEngine.IsInitialized())
        {
            return;
        }

        uint groupId = hand == WeaponAudioHand.Main
            ? WwiseIdHash.WeaponMainSwitchGroupId
            : WwiseIdHash.WeaponOffSwitchGroupId;
        AkUnitySoundEngine.SetSwitch(groupId, weaponSwitchId, gameObject);
    }

    public void PostWeaponEquip(WeaponAudioHand hand)
    {
        if (!AkUnitySoundEngine.IsInitialized())
        {
            return;
        }

        uint eventId = ResolveEquipEventId(hand);
        if (eventId != WwiseIdHash.InvalidId)
        {
            AkUnitySoundEngine.PostEvent(eventId, gameObject);
        }
    }

    // Legacy attack placeholders retained until attack Wwise integration.
    public void Audio_Attack_Swing_Main()
    {
        if (AkUnitySoundEngine.IsInitialized())
        {
            AkUnitySoundEngine.PostEvent("Attack_Swing_Main", gameObject);
        }
    }

    public void Audio_Attack_Swing_Off()
    {
        if (AkUnitySoundEngine.IsInitialized())
        {
            AkUnitySoundEngine.PostEvent("Attack_Swing_Off", gameObject);
        }
    }

    public void Audio_Attack_Hit(string audioSurface)
    {
        if (AkUnitySoundEngine.IsInitialized())
        {
            AkUnitySoundEngine.SetSwitch("Material", audioSurface, gameObject);
            AkUnitySoundEngine.PostEvent("Attack_Hit", gameObject);
        }
    }

    private uint ResolveActiveHandSwitchId(WeaponSetSlot activeSet, bool offHand)
    {
        if (activeSet == WeaponSetSlot.None)
        {
            return WwiseIdHash.InvalidId;
        }

        if (offHand && _equipmentSource.IsOffHandBlocked(activeSet))
        {
            return WwiseIdHash.InvalidId;
        }

        EquipmentSlot slot = offHand
            ? EquipmentSlotRules.GetOffHandSlot(activeSet)
            : EquipmentSlotRules.GetMainHandSlot(activeSet);
        if (slot == EquipmentSlot.None || !_equipmentSource.TryGetSlotDefinition(slot, out LootDefinition definition) || definition == null)
        {
            return WwiseIdHash.InvalidId;
        }

        if (definition.Category != LootCategory.Weapon && definition.Category != LootCategory.Shield)
        {
            return WwiseIdHash.InvalidId;
        }

        if (offHand && !EquipmentSlotRules.IsCompatible(definition, slot))
        {
            return WwiseIdHash.InvalidId;
        }

        return ResolveSwitchId(definition);
    }

    private uint ResolveSwitchId(LootDefinition definition)
    {
        if (_switchIdCache.TryGetValue(definition, out uint cached))
        {
            return cached;
        }

        uint computed = WwiseIdHash.Compute(definition.Id);
        _switchIdCache[definition] = computed;
        return computed;
    }

    private uint ResolveEquipEventId(WeaponAudioHand hand)
    {
        AK.Wwise.Event configured = hand == WeaponAudioHand.Main ? _equipWeaponMainEvent : _equipWeaponOffEvent;
        if (configured != null && configured.IsValid())
        {
            return configured.Id;
        }

        return hand == WeaponAudioHand.Main
            ? WwiseIdHash.EquipWeaponMainEventId
            : WwiseIdHash.EquipWeaponOffEventId;
    }

    private void CacheDependencies()
    {
        if (_equipmentSource == null)
        {
            _equipmentSource = GetComponent<PlayerWeaponEquipmentNetworkController>()
                ?? GetComponentInParent<PlayerWeaponEquipmentNetworkController>();
        }
    }

    private void ResetEquipmentObservation()
    {
        _equipmentObserver.Reset();
        _lastPolledRevision = int.MinValue;
    }
}
