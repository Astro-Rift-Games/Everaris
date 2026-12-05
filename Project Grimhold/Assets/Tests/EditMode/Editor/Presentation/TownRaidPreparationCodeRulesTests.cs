#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    /// <summary>The segmented six-cell code input: digit filtering, cell texts and the one validation message.</summary>
    public sealed class TownRaidPreparationCodeRulesTests
    {
        [TestCase("482913", "482913")]
        [TestCase("48a2-91", "48291")]
        [TestCase(" 4 8 2 ", "482")]
        [TestCase("4829137", "482913")]
        [TestCase("abc", "")]
        [TestCase("", "")]
        [TestCase(null, "")]
        public void Sanitize_KeepsOnlyTheFirstSixDigits(string typed, string expected)
        {
            Assert.That(TownRaidPreparationCodeRules.Sanitize(typed), Is.EqualTo(expected));
        }

        [Test]
        public void Sanitize_DropsNonAsciiDigitsThatCharIsDigitWouldAccept()
        {
            // Arabic-indic digits are "digits" for char.IsDigit but never a valid RaidCode.
            Assert.That(TownRaidPreparationCodeRules.Sanitize("٣٤12"), Is.EqualTo("12"));
        }

        [Test]
        public void CellText_ShowsOneDigitPerCellAndEmptyBeyondTheTypedLength()
        {
            string[] cells = new string[RaidCode.Length];
            for (int index = 0; index < cells.Length; index++)
                cells[index] = TownRaidPreparationCodeRules.CellText("4829", index);

            Assert.That(cells, Is.EqualTo(new[] { "4", "8", "2", "9", string.Empty, string.Empty }));
            Assert.That(TownRaidPreparationCodeRules.CellText("4829", -1), Is.Empty);
            Assert.That(TownRaidPreparationCodeRules.CellText("4829", RaidCode.Length), Is.Empty);
            Assert.That(TownRaidPreparationCodeRules.CellText(null, 0), Is.Empty);
        }

        [Test]
        public void ActiveCell_IsTheNextEmptyCellWhileFocusedAndTheLastOnceFull()
        {
            Assert.That(TownRaidPreparationCodeRules.ActiveCell("", true), Is.EqualTo(0));
            Assert.That(TownRaidPreparationCodeRules.ActiveCell("4829", true), Is.EqualTo(4));
            Assert.That(TownRaidPreparationCodeRules.ActiveCell("482913", true), Is.EqualTo(RaidCode.Length - 1));
            Assert.That(TownRaidPreparationCodeRules.ActiveCell("4829", false), Is.EqualTo(-1));
        }

        [Test]
        public void IsComplete_FollowsTheSharedRaidCodeRule()
        {
            Assert.That(TownRaidPreparationCodeRules.IsComplete("482913"), Is.True);
            Assert.That(TownRaidPreparationCodeRules.IsComplete("48291"), Is.False);
            Assert.That(TownRaidPreparationCodeRules.IsComplete(null), Is.False);
        }

        [Test]
        public void InvalidCodeMessage_IsTheOneTextTheActionFeedbackAlsoUses()
        {
            Assert.That(TownRaidPreparationCodeRules.InvalidCodeMessage,
                Is.EqualTo("El código debe tener exactamente 6 números."));
            Assert.That(TownRaidPreparationActionText.TryGetMessage(TownRaidPreparationActionResult.InvalidCode, out string message), Is.True);
            Assert.That(message, Is.EqualTo(TownRaidPreparationCodeRules.InvalidCodeMessage));
        }
    }
}
#endif
