/// <summary>
/// Pure rules of the segmented six-cell Raid code input: which characters are kept, what each cell shows and which
/// cell is active. Whether a typed code is acceptable stays <see cref="RaidCode.TryParse"/>: the view validates with it
/// and shows <see cref="InvalidCodeMessage"/> otherwise, the one text the action feedback shares.
/// </summary>
public static class TownRaidPreparationCodeRules
{
    public const string InvalidCodeMessage = "El código debe tener exactamente 6 números.";

    /// <summary>Keeps the first <see cref="RaidCode.Length"/> ASCII digits of <paramref name="typed"/>.</summary>
    public static string Sanitize(string typed)
    {
        if (string.IsNullOrEmpty(typed)) return string.Empty;

        var kept = new char[RaidCode.Length];
        int count = 0;
        for (int index = 0; index < typed.Length && count < kept.Length; index++)
        {
            if (typed[index] >= '0' && typed[index] <= '9') kept[count++] = typed[index];
        }

        return new string(kept, 0, count);
    }

    /// <summary>The digit shown in <paramref name="cell"/>, or empty when the code is shorter or the cell does not exist.</summary>
    public static string CellText(string code, int cell)
    {
        if (code == null || cell < 0 || cell >= RaidCode.Length || cell >= code.Length) return string.Empty;
        return code[cell].ToString();
    }

    /// <summary>
    /// The cell that receives the next digit while the field is focused (the last one once the code is complete),
    /// or -1 while it is not focused.
    /// </summary>
    public static int ActiveCell(string code, bool focused)
    {
        if (!focused) return -1;
        int typed = code?.Length ?? 0;
        return typed < RaidCode.Length ? typed : RaidCode.Length - 1;
    }

    public static bool IsComplete(string code) => RaidCode.TryParse(code, out _);
}
