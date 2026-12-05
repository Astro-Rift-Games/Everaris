#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Presentation
{
    /// <summary>Text hierarchy and state colours of the preparation panel (S4c, S5).</summary>
    public sealed class TownRaidPreparationTextStyleTests
    {
        private static Color Hex(string hex)
        {
            Assert.That(ColorUtility.TryParseHtmlString(hex, out Color color), Is.True, hex);
            return color;
        }

        [Test]
        public void EveryRoleIsAtLeastTheMinimumReadableSize()
        {
            foreach (TownRaidPreparationTextRole role in Enum.GetValues(typeof(TownRaidPreparationTextRole)))
            {
                Assert.That(TownRaidPreparationTextStyle.Size(role), Is.GreaterThanOrEqualTo(15f), role.ToString());
            }

            Assert.That(TownRaidPreparationTextStyle.MinimumFontSize, Is.EqualTo(15f));
        }

        [Test]
        public void SizesDescendFromTitleToCaption()
        {
            float title = TownRaidPreparationTextStyle.Size(TownRaidPreparationTextRole.Title);
            float section = TownRaidPreparationTextStyle.Size(TownRaidPreparationTextRole.SectionHeader);
            float body = TownRaidPreparationTextStyle.Size(TownRaidPreparationTextRole.Body);
            float secondary = TownRaidPreparationTextStyle.Size(TownRaidPreparationTextRole.Secondary);
            float caption = TownRaidPreparationTextStyle.Size(TownRaidPreparationTextRole.Caption);

            Assert.That(title, Is.EqualTo(30f));
            Assert.That(section, Is.EqualTo(18f));
            Assert.That(body, Is.EqualTo(18f));
            Assert.That(secondary, Is.EqualTo(16f));
            Assert.That(caption, Is.EqualTo(15f));
            Assert.That(title, Is.GreaterThan(section));
        }

        [Test]
        public void RolesUseTheCharcoalAccentPalette()
        {
            Assert.That(TownRaidPreparationTextStyle.TextColor(TownRaidPreparationTextRole.Title), Is.EqualTo(Hex("#E8E2D4")));
            Assert.That(TownRaidPreparationTextStyle.TextColor(TownRaidPreparationTextRole.Body), Is.EqualTo(Hex("#E8E2D4")));
            Assert.That(TownRaidPreparationTextStyle.TextColor(TownRaidPreparationTextRole.SectionHeader), Is.EqualTo(Hex("#D9B35A")));
            Assert.That(TownRaidPreparationTextStyle.TextColor(TownRaidPreparationTextRole.Secondary), Is.EqualTo(Hex("#B9B2A2")));
            Assert.That(TownRaidPreparationTextStyle.TextColor(TownRaidPreparationTextRole.Caption), Is.EqualTo(Hex("#9A9587")));
        }

        [Test]
        public void OnlySectionHeadersAreUppercase()
        {
            foreach (TownRaidPreparationTextRole role in Enum.GetValues(typeof(TownRaidPreparationTextRole)))
            {
                Assert.That(TownRaidPreparationTextStyle.Uppercase(role),
                    Is.EqualTo(role == TownRaidPreparationTextRole.SectionHeader), role.ToString());
            }
        }

        [Test]
        public void ToneColours_GreenForReady_AmberForPending_RedForFailed()
        {
            Assert.That(TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Ready), Is.EqualTo(Hex("#7FC27A")));
            Assert.That(TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Pending), Is.EqualTo(Hex("#E0A84A")));
            Assert.That(TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Failed), Is.EqualTo(Hex("#D9735F")));
            Assert.That(TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Neutral), Is.EqualTo(Hex("#B9B2A2")));
        }

        [Test]
        public void ButtonLabels_PrimaryIsGoldAndDestructiveIsRed()
        {
            Assert.That(TownRaidPreparationButtonStyle.LabelColor(TownRaidPreparationButtonRole.Normal, true),
                Is.EqualTo(Hex("#E8E2D4")));
            Assert.That(TownRaidPreparationButtonStyle.LabelColor(TownRaidPreparationButtonRole.Primary, true),
                Is.EqualTo(Hex("#D9B35A")));
            Assert.That(TownRaidPreparationButtonStyle.LabelColor(TownRaidPreparationButtonRole.Destructive, true),
                Is.EqualTo(Hex("#C0624F")));
        }

        [Test]
        public void ADisabledButtonNeverReadsMoreProminentThanAnEnabledOne()
        {
            // S4g: the Charcoal button_disabled frame is lighter than button_normal, so the label and the frame tint
            // must make the disabled button the quieter control.
            foreach (TownRaidPreparationButtonRole role in Enum.GetValues(typeof(TownRaidPreparationButtonRole)))
            {
                Color enabled = TownRaidPreparationButtonStyle.LabelColor(role, true);
                Color disabled = TownRaidPreparationButtonStyle.LabelColor(role, false);
                Assert.That(Luminance(disabled) * disabled.a, Is.LessThan(Luminance(enabled) * enabled.a), role.ToString());
            }

            Color frameEnabled = TownRaidPreparationButtonStyle.FrameTint(true);
            Color frameDisabled = TownRaidPreparationButtonStyle.FrameTint(false);
            Assert.That(frameEnabled, Is.EqualTo(Color.white));
            Assert.That(Luminance(frameDisabled), Is.LessThan(Luminance(frameEnabled)));
        }

        private static float Luminance(Color color) => 0.2126f * color.r + 0.7152f * color.g + 0.0722f * color.b;
    }
}
#endif
