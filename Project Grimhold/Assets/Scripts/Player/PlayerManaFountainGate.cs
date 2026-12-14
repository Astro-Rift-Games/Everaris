/// <summary>Shared gate reading whether the player is actively channeling a Mana Fountain (Doc 17 §7.3, US-97).</summary>
public static class PlayerManaFountainGate
{
    public static bool IsChanneling(ICharacter character) =>
        character is PlayerCharacter player && player.IsChannelingManaFountain;
}
