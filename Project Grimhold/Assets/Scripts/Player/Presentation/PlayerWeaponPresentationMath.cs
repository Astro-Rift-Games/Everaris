using UnityEngine;

/// <summary>
/// Provides deterministic, presentation-only calculations for the player's
/// weapon presentation.
/// </summary>
internal static class PlayerWeaponPresentationMath
{
    internal static Vector2 CanonicalFacing(int direction) => direction switch
    {
        0 => CharacterVisualDirectionResolver.CanonicalNorth,
        1 => CharacterVisualDirectionResolver.CanonicalNorthEast,
        2 => CharacterVisualDirectionResolver.CanonicalNorthWest,
        3 => CharacterVisualDirectionResolver.CanonicalSouth,
        4 => CharacterVisualDirectionResolver.CanonicalSouthEast,
        5 => CharacterVisualDirectionResolver.CanonicalSouthWest,
        _ => throw new System.ArgumentOutOfRangeException(nameof(direction))
    };

    internal static Vector3 ReflectAcrossFacing(Vector3 value, int direction)
    {
        Vector3 f = CanonicalFacing(direction);
        Vector3 reflected = 2 * Vector3.Dot(value, f) * f - value;
        reflected.z = value.z;
        return reflected;
    }

    internal static Quaternion ReflectedRotation(Quaternion rotation, int direction)
    {
        Vector2 f = CanonicalFacing(direction);
        return Quaternion.AngleAxis(2 * Mathf.Atan2(f.y, f.x) * Mathf.Rad2Deg, Vector3.forward) * Quaternion.Inverse(rotation);
    }

    internal static float CalculateFacingAngleDegrees(Vector2 facing)
    {
        return Mathf.Atan2(facing.y, facing.x) * Mathf.Rad2Deg;
    }

    internal static bool ShouldMirror(Vector2 facing)
    {
        return facing.x < 0f;
    }

    /// <summary>
    /// Angle correction the held visual uses under the facing pivot. A left facing mirrors the pivot across the
    /// facing axis; the weapon must instead mirror across its own art axis (sprite +Y), so the mirrored visual
    /// takes -180 - correction. Art laid along the facing (-90) is unchanged, while art held across it keeps its
    /// side of the facing instead of flipping to the other one.
    /// </summary>
    internal static float ResolveAngleCorrection(float weaponAngleCorrection, bool mirrored)
    {
        return mirrored ? -180f - weaponAngleCorrection : weaponAngleCorrection;
    }

    internal static Vector2 CalculateGripAlignedWeaponPosition(
        Vector2 weaponGripPoint,
        Vector2 weaponScale,
        float weaponAngleCorrection)
    {
        Vector2 scaledGrip = Vector2.Scale(weaponGripPoint, weaponScale);
        float angleRadians = weaponAngleCorrection * Mathf.Deg2Rad;
        float cosine = Mathf.Cos(angleRadians);
        float sine = Mathf.Sin(angleRadians);
        Vector2 rotatedGrip = new Vector2(
            scaledGrip.x * cosine - scaledGrip.y * sine,
            scaledGrip.x * sine + scaledGrip.y * cosine);

        return -rotatedGrip;
    }

    /// <summary>
    /// The held weapon shows its attack animation frame while its confirmed attack clip is inside the sequence,
    /// and its world sprite otherwise. An unarmed hand stays empty.
    /// </summary>
    internal static Sprite ResolveMainHandSprite(
        Sprite worldSprite,
        WeaponAttackSpriteAnimation attackAnimation,
        bool isAttacking,
        float attackSeconds)
    {
        return worldSprite != null &&
            attackAnimation != null &&
            isAttacking &&
            attackAnimation.TryGetSprite(attackSeconds, out Sprite frame)
                ? frame
                : worldSprite;
    }

    /// <summary>
    /// Shields intentionally cover their holding hand and glove in every facing.
    /// </summary>
    internal static int ResolveShieldSortingOrder(int itemOrder, int handOrder)
    {
        return Mathf.Max(itemOrder, handOrder + 2);
    }

    /// <summary>The Body renderer's sorting order in the player rigs; hands sort above or below it.</summary>
    internal const int BodySortingOrder = 2;

    /// <summary>
    /// A held item stays on the side of the body its holding hand is on: Walk and Sprint carry each hand
    /// across the body every cycle, and both item orders sit just under the hand orders of their side.
    /// </summary>
    internal static int ResolveHeldItemSortingOrder(int frontOrder, int backOrder, int handOrder)
    {
        return handOrder > BodySortingOrder ? frontOrder : backOrder;
    }

    /// <summary>Second hand on a front two-handed weapon (20): over it, under the front Main Hand (30).</summary>
    internal const int FrontSecondaryGripHandSortingOrder = 25;

    /// <summary>Second hand on a back two-handed weapon (-10): over it, under the back Main Hand (-2).</summary>
    internal const int BackSecondaryGripHandSortingOrder = -5;

    /// <summary>
    /// The second hand of a two-handed weapon holds the same handle as the Main Hand, so it is drawn on the
    /// weapon's side of the body. The weapon follows the Main Hand across the body in Walk and Sprint.
    /// </summary>
    internal static int ResolveSecondaryGripHandSortingOrder(int weaponOrder)
    {
        return weaponOrder > BodySortingOrder ? FrontSecondaryGripHandSortingOrder : BackSecondaryGripHandSortingOrder;
    }

    /// <summary>
    /// Head over front held items: above the weapon or shield (20-24) and the support hand and its glove (25/26),
    /// with its helmet (+1) still under the front Main Hand (30).
    /// </summary>
    internal const int HeadOverHeldItemsSortingOrder = 27;

    /// <summary>Head over a striking far hand: above the front Main Hand (30) and its glove (31).</summary>
    internal const int HeadOverStrikingFarHandSortingOrder = 32;

    /// <summary>
    /// Outside attacks a held item never draws over the head: while one is drawn in front of the body the head
    /// rises over it. A far hand striking on a south diagonal swings on the far side of the head, so the head
    /// covers that hand, its glove and its item. Otherwise the head keeps its authored order.
    /// </summary>
    internal static int ResolveHeadSortingOrder(int baseOrder, bool coverHeldItems, bool coverStrikingFarHand = false)
    {
        if (coverStrikingFarHand) return HeadOverStrikingFarHandSortingOrder;
        return coverHeldItems ? HeadOverHeldItemsSortingOrder : baseOrder;
    }

    /// <summary>
    /// On a south diagonal one hand is turned away from the viewer: the Off Hand facing south-east and the Main
    /// Hand facing south-west.
    /// </summary>
    internal static bool IsSouthDiagonalFarHand(CharacterVisualDirection direction, bool mainHand)
    {
        return direction == CharacterVisualDirection.SouthEast ? !mainHand
            : direction == CharacterVisualDirection.SouthWest && mainHand;
    }

    /// <summary>
    /// Off Hand offensive items follow their hand while the Animator owns that hand's depth. While an
    /// Off Hand attack overlay poses the hand, the depth is the facing's, independent of the overlay.
    /// </summary>
    internal static int ResolveOffHandSortingOrder(bool frontFacing, int frontOrder, int backOrder, int handOrder,
        bool handOwnsDepth = false)
    {
        return handOwnsDepth
            ? ResolveHeldItemSortingOrder(frontOrder, backOrder, handOrder)
            : frontFacing ? frontOrder : backOrder;
    }

    /// <summary>
    /// An equipped shield shows its sprite for the visual direction in every pose. Its world sprite is the
    /// fallback when a directional sprite is unavailable; an empty Off Hand stays empty.
    /// </summary>
    internal static Sprite ResolveOffHandSprite(
        Sprite worldSprite,
        DirectionalShieldSpriteSet directionalSprites,
        CharacterVisualDirection direction)
    {
        if (worldSprite == null || directionalSprites == null)
        {
            return worldSprite;
        }

        return directionalSprites.GetSprite(direction) ?? worldSprite;
    }
}
