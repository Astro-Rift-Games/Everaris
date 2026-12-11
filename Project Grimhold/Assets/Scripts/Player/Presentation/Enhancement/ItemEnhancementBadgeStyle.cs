using UnityEngine;

/// <summary>
/// Stable shared look of the slot enhancement (presentation only): the frame corner sprites, how the investment tier of an item is
/// scored, the neutral frame tint and the one material every effect layer shares. Gem and element colors are not here: they stay
/// in <see cref="EquipmentEnhancementProfile"/>. Never mutated at runtime.
/// </summary>
[CreateAssetMenu(fileName = "ItemEnhancementBadgeStyle", menuName = "Grimhold/Presentation/Item Enhancement Badge Style")]
public sealed class ItemEnhancementBadgeStyle : ScriptableObject
{
    [Header("Frame")]
    [Tooltip("Top-left corner ornament of tier 1, 2 and 3; the other corners mirror it. White: tinted at runtime.")]
    [SerializeField] private Sprite[] _frameCorners = new Sprite[3];
    [Tooltip("Frame tint of an item that is not imbued.")]
    [SerializeField] private Color _neutralFrameTint = new(0.906f, 0.871f, 0.788f, 1f);

    [Header("Tier (investment score)")]
    [SerializeField, Min(0)] private int _socketWeight = 1;
    [SerializeField, Min(0)] private int _gradeWeight = 1;
    [SerializeField, Min(0)] private int _armorLevelWeight = 2;
    [SerializeField, Min(0)] private int _imbueWeight = 2;
    [Tooltip("Ascending scores that reach tier 1, 2 and 3.")]
    [SerializeField] private int[] _tierThresholds = { 1, 4, 8 };

    [Header("Effects")]
    [Tooltip("The one UI material every effect layer of every cell shares.")]
    [SerializeField] private Material _glowMaterial;

    public Color NeutralFrameTint => _neutralFrameTint;
    public Material GlowMaterial => _glowMaterial;
    public int TierCount => _tierThresholds == null ? 0 : _tierThresholds.Length;

    /// <summary>The corner ornament of a tier 1..3; null for tier 0 or a tier without an ornament.</summary>
    public Sprite GetFrameCornerSprite(int tier) =>
        _frameCorners != null && tier >= 1 && tier <= _frameCorners.Length ? _frameCorners[tier - 1] : null;

    /// <summary>The investment score of an item: filled sockets, grade rank, armor level and imbuing, each by its weight.</summary>
    public int GetScore(int filledSockets, WeaponScalingGrade grade, int armorLevel, bool imbued) =>
        filledSockets * _socketWeight + (int)grade * _gradeWeight + Mathf.Max(0, armorLevel) * _armorLevelWeight + (imbued ? _imbueWeight : 0);

    /// <summary>How many thresholds the score reaches, 0..<see cref="TierCount"/>.</summary>
    public int GetTier(int score)
    {
        int tier = 0;
        if (_tierThresholds == null) return tier;
        for (int index = 0; index < _tierThresholds.Length; index++)
        {
            if (score >= _tierThresholds[index]) tier = index + 1;
        }

        return tier;
    }
}
