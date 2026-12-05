#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Presentation
{
    /// <summary>Procedural pixel glyphs of the preparation panel.</summary>
    public sealed class TownRaidPreparationIconsTests
    {
        [Test]
        public void EveryKindIsACachedPointFilteredSpriteWithVisiblePixels()
        {
            foreach (TownRaidPreparationIconKind kind in Enum.GetValues(typeof(TownRaidPreparationIconKind)))
            {
                Sprite sprite = TownRaidPreparationIcons.Get(kind);
                Assert.That(sprite, Is.Not.Null, kind.ToString());
                Assert.That(TownRaidPreparationIcons.Get(kind), Is.SameAs(sprite), "Sprites are created once.");
                Assert.That(sprite.texture.filterMode, Is.EqualTo(FilterMode.Point), kind.ToString());

                bool anyOpaque = false;
                foreach (Color32 pixel in sprite.texture.GetPixels32()) anyOpaque |= pixel.a == 255;
                Assert.That(anyOpaque, Is.True, kind.ToString());
            }
        }

        [Test]
        public void TonesMapToDistinctGlyphs_AndNeutralIsNotTheFailedCross()
        {
            Assert.That(TownRaidPreparationIcons.ForTone(TownRaidPreparationTone.Ready), Is.EqualTo(TownRaidPreparationIconKind.Check));
            Assert.That(TownRaidPreparationIcons.ForTone(TownRaidPreparationTone.Failed), Is.EqualTo(TownRaidPreparationIconKind.Cross));
            Assert.That(TownRaidPreparationIcons.ForTone(TownRaidPreparationTone.Pending), Is.EqualTo(TownRaidPreparationIconKind.Pending));
            Assert.That(TownRaidPreparationIcons.ForTone(TownRaidPreparationTone.Neutral), Is.EqualTo(TownRaidPreparationIconKind.Info));
        }

        [Test]
        public void TeamKindsHaveTheirOwnGlyph()
        {
            Assert.That(TownRaidPreparationIcons.ForTeamKind(TownRaidPreparationTeamKind.Solo),
                Is.SameAs(TownRaidPreparationIcons.Get(TownRaidPreparationIconKind.Solo)));
            Assert.That(TownRaidPreparationIcons.ForTeamKind(TownRaidPreparationTeamKind.Duo),
                Is.SameAs(TownRaidPreparationIcons.Get(TownRaidPreparationIconKind.Duo)));
        }
    }
}
#endif
