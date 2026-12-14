/// <summary>Shared gate reading the player's authoritative raised-shield defense state (Doc 17 §7.4).</summary>
public static class PlayerShieldDefenseGate
{
    public static bool IsDefending(ICharacter character) => character is PlayerCharacter player && player.IsDefending;
}
