using UnityEngine;

/// <summary>
/// Presents the player's equipped armor visually by layering copies of the base modular sprites.
/// Driven through the same read-only visual contract in Raid and Town.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(PlayerWeaponPresenter.FreeAimExecutionOrder + 100)]
public sealed class PlayerArmorPresenter : MonoBehaviour
{
    [Header("Dependencies")]
    [SerializeField]
    private MonoBehaviour _equipmentSource;

    [Header("Base Renderers (Source)")]
    [SerializeField] private SpriteRenderer _headBase;
    [SerializeField] private SpriteRenderer _bodyBase;
    [SerializeField] private SpriteRenderer _leftHandBase;
    [SerializeField] private SpriteRenderer _rightHandBase;
    [SerializeField] private SpriteRenderer _legsBase;

    [Header("Armor Renderers (Target)")]
    [SerializeField] private SpriteRenderer _helmetVisual;
    [SerializeField] private SpriteRenderer _armorVisual;
    [SerializeField] private SpriteRenderer _leftGloveVisual;
    [SerializeField] private SpriteRenderer _rightGloveVisual;
    [SerializeField] private SpriteRenderer _bootsVisual;

    [Header("Default Outfit (visual-only fallback)")]
    [SerializeField] private DefaultCharacterOutfit _defaultOutfit;

    private int _lastEquipmentRevision = -1;
    private IEquipmentVisualSource _visualSource;
    private bool _hasBoundVisualSource;

    // Cache the resolved definitions so we don't fetch them every frame
    private EquipmentVisualDefinition _helmetConfig;
    private EquipmentVisualDefinition _armorConfig;
    private EquipmentVisualDefinition _glovesConfig;
    private EquipmentVisualDefinition _bootsConfig;

    private void Awake()
    {
        CacheDependencies();
    }

    private void OnEnable() => InitializePresentation();

    /// <summary>Binds the existing equipment-visual contract for editor previews.</summary>
    internal void BindEquipmentVisualSource(IEquipmentVisualSource source)
    {
        _visualSource = source ?? throw new System.ArgumentNullException(nameof(source));
        _hasBoundVisualSource = true;
    }

    /// <summary>Resolves equipment and synchronizes the rig without requiring Unity callbacks.</summary>
    internal void InitializePresentation()
    {
        _lastEquipmentRevision = -1;
        CacheDependencies();
        ResolveEquipmentVisualConfigs();
        UpdateVisualsToMatchBase();
    }

    private void LateUpdate() => PresentFrame();

    /// <summary>Copies the final evaluated sprites after weapon presentation (execution order 200).</summary>
    internal void PresentFrame()
    {
        if (_visualSource == null)
        {
            return;
        }

        int currentRevision = _visualSource.ObservedEquipmentRevision;
        if (_lastEquipmentRevision != currentRevision)
        {
            ResolveEquipmentVisualConfigs();
            _lastEquipmentRevision = currentRevision;
        }

        UpdateVisualsToMatchBase();
    }

    private void ResolveEquipmentVisualConfigs()
    {
        _helmetConfig = GetVisualConfig(EquipmentSlot.Helmet);
        // Armor and Boots fall back to the visual-only default outfit; an equipped config always wins.
        _armorConfig = GetVisualConfig(EquipmentSlot.Armor) ?? GetDefaultOutfitBody();
        _glovesConfig = GetVisualConfig(EquipmentSlot.Gloves);
        _bootsConfig = GetVisualConfig(EquipmentSlot.Boots) ?? GetDefaultOutfitLegs();

        // Update presence and static properties (tints) based on config
        ApplyConfigToTarget(_helmetConfig, _helmetVisual);
        ApplyConfigToTarget(_armorConfig, _armorVisual);
        
        ApplyConfigToTarget(_glovesConfig, _leftGloveVisual);
        ApplyConfigToTarget(_glovesConfig, _rightGloveVisual);
        ApplyGloveBaseVisibility();
        
        ApplyConfigToTarget(_bootsConfig, _bootsVisual);
    }

    private void ApplyGloveBaseVisibility()
    {
        bool showBaseHands = _glovesConfig == null;

        if (_leftHandBase != null)
        {
            _leftHandBase.enabled = showBaseHands;
        }

        if (_rightHandBase != null)
        {
            _rightHandBase.enabled = showBaseHands;
        }
    }

    private EquipmentVisualDefinition GetVisualConfig(EquipmentSlot slot)
    {
        if (_visualSource != null && _visualSource.TryGetSlotDefinition(slot, out LootDefinition definition))
        {
            return definition.EquipmentVisualDefinition;
        }
        return null;
    }

    private EquipmentVisualDefinition GetDefaultOutfitBody()
    {
        return _defaultOutfit != null ? _defaultOutfit.BodyVisual : null;
    }

    private EquipmentVisualDefinition GetDefaultOutfitLegs()
    {
        return _defaultOutfit != null ? _defaultOutfit.LegsVisual : null;
    }

    private void ApplyConfigToTarget(EquipmentVisualDefinition config, SpriteRenderer target)
    {
        if (target == null) return;
        
        if (config == null)
        {
            target.enabled = false;
            return;
        }
        
        target.enabled = true;
        target.color = config.UsesBaseSpritesAsPlaceholder ? config.Tint : Color.white;
    }

    private void UpdateVisualsToMatchBase()
    {
        SyncSprite(_headBase, _helmetVisual, _helmetConfig);
        SyncSprite(_bodyBase, _armorVisual, _armorConfig);
        SyncSprite(_leftHandBase, _leftGloveVisual, _glovesConfig);
        SyncSprite(_rightHandBase, _rightGloveVisual, _glovesConfig);
        SyncSprite(_legsBase, _bootsVisual, _bootsConfig);
    }

    private void SyncSprite(SpriteRenderer source, SpriteRenderer target, EquipmentVisualDefinition config)
    {
        if (source != null && target != null && target.enabled && config != null)
        {
            target.sprite = config.ResolveSprite(source.sprite);
            
            // Follow animated renderer state while keeping the equipment deterministically above its base part.
            target.flipX = source.flipX;
            target.flipY = source.flipY;
            target.sortingOrder = EquipmentLayerSortingRule.ResolveEquipmentSortingOrder(source.sortingOrder);
            target.sortingLayerID = source.sortingLayerID;
        }
    }

    private void CacheDependencies()
    {
        if (_hasBoundVisualSource) return;
        _visualSource = _equipmentSource as IEquipmentVisualSource;
        if (_visualSource != null)
        {
            return;
        }

        MonoBehaviour[] candidates = GetComponentsInParent<MonoBehaviour>(true);
        for (int index = 0; index < candidates.Length; index++)
        {
            if (candidates[index] is not IEquipmentVisualSource source)
            {
                continue;
            }

            _equipmentSource = candidates[index];
            _visualSource = source;
            return;
        }
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        CacheDependencies();
    }
#endif
}
