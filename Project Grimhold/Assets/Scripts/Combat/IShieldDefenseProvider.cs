/// <summary>
/// Narrow contract exposing an enemy's authoritative directional shield defense state and mitigation
/// without coupling shared character or movement controllers to a concrete enemy implementation.
/// </summary>
public interface IShieldDefenseProvider
{
    bool IsShieldRaised { get; }
    float GuardMovementSpeedMultiplier { get; }
    bool ShouldFaceTargetWhileGuarding { get; }
    float ApplyShieldMitigation(in DamageRequest request, float incomingDamage, out bool wasBlocked);
    float ApplySecondaryMagicalMitigation(in DamageRequest request, float secondaryMagicalDamage);
}
