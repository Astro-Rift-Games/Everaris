using Fusion;

/// <summary>
/// Optional provider for bonus loot held by an enemy outside its own random loot table
/// (e.g., items stolen by a Goblin Raider inside its 3-slot internal bag).
/// Transferred intact into reserved corpse container slots on death without reroll or Luck/Chaos modifiers.
/// </summary>
public interface IEnemyCorpseBonusLootProvider
{
    bool HasBonusCorpseLoot { get; }
    void TransferBonusLootToCorpseAuthoritative(NetworkLootContainer corpseContainer, NetworkRunner runner);
}
