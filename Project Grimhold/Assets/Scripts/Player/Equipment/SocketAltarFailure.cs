/// <summary>Why a Dungeon socket Altar unlock was rejected (TASK-349 T1). <see cref="None"/> is the only success.</summary>
public enum SocketAltarFailure
{
    None = 0,
    /// <summary>The request addresses no usable backpack slot, or the spans or the catalog cannot hold an unlock.</summary>
    InvalidRequest = 1,
    /// <summary>The target is not an equipment piece that can carry gem sockets.</summary>
    InvalidTarget = 2,
    /// <summary>The target record cannot be decoded or re-encoded for its piece, so nothing is grown or truncated.</summary>
    NotRepresentable = 3,
    /// <summary>The piece already has the maximum sockets of its kind (<see cref="GemSocketRules.MaxSockets"/>).</summary>
    MaximumReached = 4,
    /// <summary>The backpack does not hold the Rune Fragments and Attunement Gems of the cost row.</summary>
    InsufficientMaterials = 5,
    /// <summary>The sacrifice slot does not hold an equipment piece that can be valued.</summary>
    InvalidSacrifice = 6,
    /// <summary>The sacrifice slot is the slot of the target piece.</summary>
    SacrificeIsTarget = 7,
    /// <summary>The sacrificed instance is worth less than the threshold of the ordinal being unlocked.</summary>
    InsufficientSacrificeValue = 8
}
