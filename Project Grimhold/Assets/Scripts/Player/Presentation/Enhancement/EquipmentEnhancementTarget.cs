using System;
using UnityEngine;

/// <summary>
/// One decorated renderer of the player rig: the base renderer another presenter drives, the overlay renderer that mirrors it
/// and, for hand pieces, the aura particles. Serialized into <see cref="PlayerEquipmentEnhancementPresenter"/>.
/// </summary>
[Serializable]
public sealed class EquipmentEnhancementTarget
{
    [SerializeField] private EquipmentEnhancementTargetKind _kind;
    [Tooltip("The sprite renderer whose sprite, flip, sorting and enabled state the overlay mirrors. Never modified.")]
    [SerializeField] private SpriteRenderer _base;
    [Tooltip("Draws the enhancement over the base with the shared overlay material. Mirrors the base every frame.")]
    [SerializeField] private SpriteRenderer _overlay;
    [Tooltip("Optional element aura of an imbued hand piece. Plays only while the piece is imbued and visible.")]
    [SerializeField] private ParticleSystem _aura;

    private ParticleSystemRenderer _auraRenderer;

    public EquipmentEnhancementTarget(EquipmentEnhancementTargetKind kind, SpriteRenderer baseRenderer, SpriteRenderer overlay,
        ParticleSystem aura = null)
    {
        _kind = kind;
        _base = baseRenderer;
        _overlay = overlay;
        _aura = aura;
    }

    public EquipmentEnhancementTargetKind Kind => _kind;
    public SpriteRenderer Base => _base;
    public SpriteRenderer Overlay => _overlay;
    public ParticleSystem Aura => _aura;

    /// <summary>The look resolved from the equipped unit; refreshed only when the equipment changes.</summary>
    internal EquipmentEnhancementLook Look { get; set; }

    internal bool AuraActive { get; set; }

    internal ParticleSystemRenderer AuraRenderer =>
        _auraRenderer != null || _aura == null ? _auraRenderer : _auraRenderer = _aura.GetComponent<ParticleSystemRenderer>();
}
