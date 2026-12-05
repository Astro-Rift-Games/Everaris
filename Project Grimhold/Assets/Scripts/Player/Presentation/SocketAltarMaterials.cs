/// <summary>
/// The materials payment of the selected target as the panel shows it (TASK-349 S4): what the next socket requires, from
/// <see cref="SocketAltarRules"/>, and what the backpack holds summed across its stacks.
/// </summary>
public readonly struct SocketAltarMaterials
{
    public readonly int FragmentsRequired;
    public readonly int FragmentsOwned;
    public readonly int AttunementGemsRequired;
    public readonly int AttunementGemsOwned;

    public SocketAltarMaterials(int fragmentsRequired, int fragmentsOwned, int attunementGemsRequired, int attunementGemsOwned)
    {
        FragmentsRequired = fragmentsRequired;
        FragmentsOwned = fragmentsOwned;
        AttunementGemsRequired = attunementGemsRequired;
        AttunementGemsOwned = attunementGemsOwned;
    }
}
