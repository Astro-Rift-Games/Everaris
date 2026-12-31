using UnityEngine;

/// <summary>Immutable authored configuration for one ability.</summary>
[CreateAssetMenu(fileName = "NewAbilityDefinition", menuName = "Grimhold/Abilities/Ability Definition")]
public sealed class AbilityDefinition : ScriptableObject
{
    [SerializeField]
    private string _id;

    [SerializeField]
    private CharacterAttributeRequirements _attributeRequirements = new();

    [SerializeField]
    private AbilityResourceType _resource;

    [SerializeField]
    private int _cost;

    [SerializeField]
    private float _cooldownSeconds;

    [Header("Continuous / Toggle (Doc 11 §8.1)")]
    [Tooltip("Keeps running after activation while it pays Cost Per Second. Pressing its slot again ends it, and Cooldown Seconds separates manual activations and deactivations.")]
    [SerializeField]
    private bool _isContinuous;

    [Tooltip("Resource charged for every full second of execution, after the activation cost.")]
    [SerializeField]
    private int _costPerSecond;

    [Tooltip("The active ability keeps running under Stun.")]
    [SerializeField]
    private bool _toleratesStun;

    [Tooltip("The active ability keeps running when the character is knocked back.")]
    [SerializeField]
    private bool _toleratesKnockback;

    [Header("Collapse (Doc 20 §5-§6)")]
    [Tooltip("Explicit rift compatibility: when the ability's impact resolves, the dormant active collapse rifts within its reach start their cycle. It never depends on the ability's VFX.")]
    [SerializeField]
    private bool _activatesCollapseRifts;

    [Header("Display (presentation only, not validated)")]
    [SerializeField]
    private string _displayName;

    [SerializeField, TextArea]
    private string _description;

    [SerializeField]
    private Sprite _icon;

    public string Id => _id;
    public string DisplayName => string.IsNullOrWhiteSpace(_displayName) ? _id ?? string.Empty : _displayName;
    public string Description => _description ?? string.Empty;
    public Sprite Icon => _icon;
    public AbilityId AbilityId => AbilityId.TryCreate(_id, out AbilityId abilityId) ? abilityId : default;
    public CharacterAttributeRequirements AttributeRequirements => _attributeRequirements;
    public AbilityResourceType Resource => _resource;
    public int Cost => _cost;
    public float CooldownSeconds => _cooldownSeconds;
    public bool IsContinuous => _isContinuous;
    public int CostPerSecond => _costPerSecond;
    public bool ActivatesCollapseRifts => _activatesCollapseRifts;

    public bool AreAttributeRequirementsSatisfiedBy(in CharacterAttributeState attributes) =>
        _attributeRequirements != null && _attributeRequirements.IsSatisfiedBy(attributes);

    /// <summary>
    /// True when this ability declares that an active execution keeps running under <paramref name="reason"/>. Only a
    /// continuous ability can declare it, and only for Stun and Knockback.
    /// </summary>
    public bool ToleratesInterruption(AbilityExecutionStopReason reason) => _isContinuous && reason switch
    {
        AbilityExecutionStopReason.Stun => _toleratesStun,
        AbilityExecutionStopReason.Knockback => _toleratesKnockback,
        _ => false
    };

    public bool TryValidate(out string error)
    {
        if (!AbilityId.TryCreate(_id, out _))
        {
            error = $"Ability definition on asset '{name}' has invalid ID '{_id}'.";
            return false;
        }

        if (_attributeRequirements == null)
        {
            error = $"Ability definition '{_id}' has missing attribute requirements.";
            return false;
        }

        if (!_attributeRequirements.TryValidate(out string requirementError))
        {
            error = $"Ability definition '{_id}' has invalid attribute requirements: {requirementError}";
            return false;
        }

        if (_resource != AbilityResourceType.Stamina && _resource != AbilityResourceType.Mana)
        {
            error = $"Ability definition '{_id}' has invalid resource '{_resource}'.";
            return false;
        }

        if (_cost <= 0)
        {
            error = $"Ability definition '{_id}' has invalid cost '{_cost}'.";
            return false;
        }

        if (float.IsNaN(_cooldownSeconds) || float.IsInfinity(_cooldownSeconds) || _cooldownSeconds <= 0f)
        {
            error = $"Ability definition '{_id}' has invalid cooldown '{_cooldownSeconds}'.";
            return false;
        }

        if (_isContinuous && _costPerSecond <= 0)
        {
            error = $"Ability definition '{_id}' is continuous and has invalid cost per second '{_costPerSecond}'.";
            return false;
        }

        if (!_isContinuous && (_costPerSecond != 0 || _toleratesStun || _toleratesKnockback))
        {
            error = $"Ability definition '{_id}' is not continuous but declares a cost per second or a crowd control tolerance.";
            return false;
        }

        error = null;
        return true;
    }
}
