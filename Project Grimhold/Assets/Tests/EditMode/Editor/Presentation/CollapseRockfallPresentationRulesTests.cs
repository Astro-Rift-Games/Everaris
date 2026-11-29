#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    public sealed class CollapseRockfallPresentationRulesTests
    {
        private static CollapseRockfallNetState State(
            CollapseRockfallStage stage, int sequence = 1, int start = 100, int impact = 160, int end = 190) =>
            new CollapseRockfallNetState
            {
                Stage = stage,
                Sequence = sequence,
                StartTick = start,
                ImpactTick = impact,
                EndTick = end
            };

        [Test]
        public void IsVisible_OnlyWarningAndImpact()
        {
            Assert.That(CollapseRockfallPresentationRules.IsVisible(CollapseRockfallStage.Inactive), Is.False);
            Assert.That(CollapseRockfallPresentationRules.IsVisible(CollapseRockfallStage.Warning), Is.True);
            Assert.That(CollapseRockfallPresentationRules.IsVisible(CollapseRockfallStage.Impact), Is.True);
        }

        [Test]
        public void IsNewRockfall_DetectsReusedSlotBySequence_AndIgnoresInactive()
        {
            Assert.That(CollapseRockfallPresentationRules.IsNewRockfall(0, State(CollapseRockfallStage.Warning, sequence: 1)), Is.True);
            Assert.That(CollapseRockfallPresentationRules.IsNewRockfall(1, State(CollapseRockfallStage.Warning, sequence: 1)), Is.False);
            Assert.That(CollapseRockfallPresentationRules.IsNewRockfall(1, State(CollapseRockfallStage.Impact, sequence: 1)), Is.False);
            Assert.That(CollapseRockfallPresentationRules.IsNewRockfall(1, State(CollapseRockfallStage.Warning, sequence: 9)), Is.True);
            Assert.That(CollapseRockfallPresentationRules.IsNewRockfall(1, State(CollapseRockfallStage.Inactive, sequence: 9)), Is.False);
        }

        [Test]
        public void EnteredImpact_IsTrueOnlyOnTheFrameImpactStarts()
        {
            Assert.That(CollapseRockfallPresentationRules.EnteredImpact(CollapseRockfallStage.Warning, CollapseRockfallStage.Impact), Is.True);
            Assert.That(CollapseRockfallPresentationRules.EnteredImpact(CollapseRockfallStage.Inactive, CollapseRockfallStage.Impact), Is.True);
            Assert.That(CollapseRockfallPresentationRules.EnteredImpact(CollapseRockfallStage.Impact, CollapseRockfallStage.Impact), Is.False);
            Assert.That(CollapseRockfallPresentationRules.EnteredImpact(CollapseRockfallStage.Warning, CollapseRockfallStage.Warning), Is.False);
            Assert.That(CollapseRockfallPresentationRules.EnteredImpact(CollapseRockfallStage.Impact, CollapseRockfallStage.Inactive), Is.False);
        }

        [Test]
        public void WarningProgress_IsDerivedFromTicks_SoLateJoinersSeeTheRightProgress()
        {
            var warning = State(CollapseRockfallStage.Warning, start: 100, impact: 160);

            Assert.That(CollapseRockfallPresentationRules.WarningProgress(warning, 100), Is.EqualTo(0f));
            Assert.That(CollapseRockfallPresentationRules.WarningProgress(warning, 130), Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(CollapseRockfallPresentationRules.WarningProgress(warning, 160), Is.EqualTo(1f));
            Assert.That(CollapseRockfallPresentationRules.WarningProgress(warning, 90), Is.EqualTo(0f), "Before the start clamps to 0.");
            Assert.That(CollapseRockfallPresentationRules.WarningProgress(warning, 500), Is.EqualTo(1f), "After the impact clamps to 1.");
            Assert.That(CollapseRockfallPresentationRules.WarningProgress(State(CollapseRockfallStage.Warning, start: 100, impact: 100), 100), Is.EqualTo(1f));
        }

        [Test]
        public void ImpactProgress_SpansImpactToEndTick()
        {
            var impact = State(CollapseRockfallStage.Impact, impact: 160, end: 190);

            Assert.That(CollapseRockfallPresentationRules.ImpactProgress(impact, 160), Is.EqualTo(0f));
            Assert.That(CollapseRockfallPresentationRules.ImpactProgress(impact, 175), Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(CollapseRockfallPresentationRules.ImpactProgress(impact, 190), Is.EqualTo(1f));
            Assert.That(CollapseRockfallPresentationRules.ImpactProgress(impact, 100), Is.EqualTo(0f));
            Assert.That(CollapseRockfallPresentationRules.ImpactProgress(impact, 999), Is.EqualTo(1f));
            Assert.That(CollapseRockfallPresentationRules.ImpactProgress(State(CollapseRockfallStage.Impact, impact: 160, end: 160), 160), Is.EqualTo(1f));
        }

        [Test]
        public void WarningFill_GrowsMonotonicallyToTheFullArea_AndStaysLegible()
        {
            float previousScale = -1f;
            for (int i = 0; i <= 20; i++)
            {
                float progress = i / 20f;
                float scale = CollapseRockfallPresentationRules.WarningFillScale(progress);
                float alpha = CollapseRockfallPresentationRules.WarningFillAlpha(progress);

                Assert.That(scale, Is.GreaterThan(previousScale));
                Assert.That(scale, Is.InRange(0.2f, 1f));
                Assert.That(alpha, Is.InRange(0.2f, 1f), "The marker must always stay visible but never fully opaque noise.");
                previousScale = scale;
            }

            Assert.That(CollapseRockfallPresentationRules.WarningFillScale(1f), Is.EqualTo(1f).Within(1e-5f));
            Assert.That(CollapseRockfallPresentationRules.WarningFillScale(-5f), Is.EqualTo(CollapseRockfallPresentationRules.WarningFillScale(0f)));
            Assert.That(CollapseRockfallPresentationRules.WarningFillScale(5f), Is.EqualTo(1f).Within(1e-5f));
        }

        [Test]
        public void ImpactFade_GoesFromOpaqueToGone_WhileTheDustExpands()
        {
            Assert.That(CollapseRockfallPresentationRules.ImpactAlpha(0f), Is.EqualTo(1f));
            Assert.That(CollapseRockfallPresentationRules.ImpactAlpha(1f), Is.EqualTo(0f));
            Assert.That(CollapseRockfallPresentationRules.ImpactAlpha(0.5f), Is.InRange(0.01f, 0.99f));
            Assert.That(CollapseRockfallPresentationRules.ImpactScale(0f), Is.EqualTo(1f));
            Assert.That(CollapseRockfallPresentationRules.ImpactScale(1f), Is.GreaterThan(1f));
        }

        [Test]
        public void MarkerDiameter_IsTwiceTheRadius_AndNeverNegative()
        {
            Assert.That(CollapseRockfallPresentationRules.MarkerDiameter(1.25f), Is.EqualTo(2.5f));
            Assert.That(CollapseRockfallPresentationRules.MarkerDiameter(0f), Is.EqualTo(0f));
            Assert.That(CollapseRockfallPresentationRules.MarkerDiameter(-3f), Is.EqualTo(0f));
        }
    }
}
#endif
