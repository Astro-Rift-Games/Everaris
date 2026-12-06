using NUnit.Framework;
using UnityEngine;
using System.Reflection;
using Spawning;

public class DungeonPressureHybridProgressionTests
{
    private const float DeltaTime = 1f / 60f; // 60 Hz tick rate

    private const int TicksPerSecond = 60;
    private const int TotalSecs = 900;
    private const int TotalTicks = TotalSecs * TicksPerSecond;
    private const int ReinforcementsSecs = 300;
    private const int CriticalSecs = 120;
    private const int CollapseSecs = 120;
    private const int InstabilityThreshold = 100;
    private const int MinIntervalSecs = 60;
    private const int MinCollapseStartSecs = 480;

    private DungeonPressureConfig CreateTestConfig()
    {
        DungeonPressureConfig config;
        try
        {
            config = ScriptableObject.CreateInstance<DungeonPressureConfig>();
        }
        catch
        {
            config = (DungeonPressureConfig)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(DungeonPressureConfig));
        }
        var type = typeof(DungeonPressureConfig);

        type.GetField("_totalDurationSeconds", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, 900); // 15 min
        type.GetField("_reinforcementsThresholdSeconds", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, 300); // 5 min
        type.GetField("_criticalPressureThresholdSeconds", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, 120); // 2 min
        type.GetField("_collapseDurationSeconds", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, 120); // 2 min
        type.GetField("_maxGlobalEnemies", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, 40);

        type.GetField("_e0InstabilityThreshold", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, 100);
        type.GetField("_e0MinIntervalSeconds", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, 60);
        type.GetField("_e1InstabilityThreshold", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, 150);
        type.GetField("_e1MinIntervalSeconds", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, 60);
        type.GetField("_e2InstabilityThreshold", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, 200);
        type.GetField("_e2MinIntervalSeconds", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, 60);
        type.GetField("_minCollapseStartElapsedSeconds", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, 480); // 8 min

        type.GetField("_ordinaryEnemyPoints", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, 1);
        type.GetField("_eliteEnemyPoints", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, 5);
        type.GetField("_bossEnemyPoints", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, 15);
        type.GetField("_reinforcementEnemyPoints", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, 2);

        type.GetField("_conventionalTreasurePoints", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, 10);
        type.GetField("_divineTreasurePoints", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, 20);
        type.GetField("_cursedTreasurePoints", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, 25);
        type.GetField("_chaosTreasurePoints", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, 30);

        type.GetField("_normalPolicy", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, new ReinforcementPolicy { PopulationBudget = 0 });
        type.GetField("_reinforcementsPolicy", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, new ReinforcementPolicy { PopulationBudget = 5, EvaluationIntervalSeconds = 15f, MaxSpawnsPerAttempt = 2 });
        type.GetField("_criticalPressurePolicy", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, new ReinforcementPolicy { PopulationBudget = 10, EvaluationIntervalSeconds = 5f, MaxSpawnsPerAttempt = 5 });
        type.GetField("_collapsePolicy", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, new ReinforcementPolicy { PopulationBudget = 15, EvaluationIntervalSeconds = 3f, MaxSpawnsPerAttempt = 5 });

        return config;
    }

    [Test]
    public void Step_TimeOnlyProgression_AdvancesPhasesAndClosesAt17Min()
    {
        var run = new ClockRun();

        // E1 (Reinforcements) starts when 300 s remain, i.e. at 600 s elapsed. The resolver rounds the
        // remaining seconds up in float arithmetic, so the switch lands on that tick or the next one.
        int e1Tick = run.StepUntilPhaseChange(TotalTicks);
        Assert.AreEqual(DungeonPressurePhase.Reinforcements, run.Phase);
        Assert.That(e1Tick, Is.InRange(600 * TicksPerSecond, (600 * TicksPerSecond) + 1), "E1 must start at 10:00 elapsed (total - reinforcements).");

        // E2 (CriticalPressure) starts when 120 s remain, i.e. at 780 s elapsed.
        int e2Tick = run.StepUntilPhaseChange(TotalTicks);
        Assert.AreEqual(DungeonPressurePhase.CriticalPressure, run.Phase);
        Assert.That(e2Tick, Is.InRange(780 * TicksPerSecond, (780 * TicksPerSecond) + 1), "E2 must start at 13:00 elapsed (total - critical).");

        // E3 (Collapse) starts exactly when the countdown reaches 0, i.e. at 900 s elapsed.
        int e3Tick = run.StepUntilPhaseChange(TotalTicks);
        Assert.AreEqual(DungeonPressurePhase.Collapse, run.Phase);
        Assert.AreEqual(900 * TicksPerSecond, e3Tick, "E3 must start at 15:00 elapsed (total).");
        Assert.AreEqual(120 * TicksPerSecond, run.CollapseRemainingTicks);

        // Step remaining collapse ticks -> Stopped at exactly 17 min
        run.StepTicks(run.CollapseRemainingTicks);

        Assert.AreEqual(DungeonPressureState.Stopped, run.State);
        Assert.AreEqual(1020 * TicksPerSecond, run.TotalElapsedTicks); // Exactly 17 minutes
    }

    [Test]
    public void Step_Instability_AdvancesNormalToReinforcements_WhenThresholdReachedAfterMinInterval()
    {
        int remainingTicks = 900 * 60;
        int collapseRemainingTicks = 0;
        DungeonPressureState state = DungeonPressureState.Running;
        DungeonPressurePhase phase = DungeonPressurePhase.Normal;
        int currentInstability = 0;
        int phaseElapsedTicks = 0;
        int totalElapsedTicks = 0;

        // Step 60 seconds (min interval requirement = 60s)
        for (int i = 0; i < 60 * 60; i++)
        {
            DungeonPressureClock.Step(
                ref remainingTicks,
                ref collapseRemainingTicks,
                ref state,
                ref phase,
                ref currentInstability,
                ref phaseElapsedTicks,
                ref totalElapsedTicks,
                isRaidInProgress: true,
                isRaidClosingOrFinished: false,
                reinforcementsThresholdSecs: 300,
                criticalPressureThresholdSecs: 120,
                collapseDurationSecs: 120,
                totalDurationSecs: 900,
                instabilityThreshold: 100,
                minIntervalSecs: 60,
                minCollapseStartElapsedSecs: 480,
                deltaTime: DeltaTime);
        }

        Assert.AreEqual(DungeonPressurePhase.Normal, phase);

        // Instability threshold reached with overflow (100 threshold, but 125 accumulated)
        currentInstability = 125;

        // One step should trigger transition and discard overflow
        DungeonPressureClock.Step(
            ref remainingTicks,
            ref collapseRemainingTicks,
            ref state,
            ref phase,
            ref currentInstability,
            ref phaseElapsedTicks,
            ref totalElapsedTicks,
            isRaidInProgress: true,
            isRaidClosingOrFinished: false,
            reinforcementsThresholdSecs: 300,
            criticalPressureThresholdSecs: 120,
            collapseDurationSecs: 120,
            totalDurationSecs: 900,
            instabilityThreshold: 100,
            minIntervalSecs: 60,
            minCollapseStartElapsedSecs: 480,
            deltaTime: DeltaTime);

        Assert.AreEqual(DungeonPressurePhase.Reinforcements, phase);
        Assert.AreEqual(0, currentInstability, "Overflow points must be completely discarded and reset to 0.");
        Assert.AreEqual(0, phaseElapsedTicks, "Phase elapsed ticks must reset to 0 upon transition.");
        Assert.AreEqual((900 * 60) - (60 * 60 + 1), remainingTicks, "Remaining ticks stay anchored to the expedition start: the instability advance must not reset them to the reinforcements threshold.");
    }

    [Test]
    public void Step_Instability_SaturatesAtCap_WhenThresholdReachedBeforeMinInterval()
    {
        int remainingTicks = 900 * 60;
        int collapseRemainingTicks = 0;
        DungeonPressureState state = DungeonPressureState.Running;
        DungeonPressurePhase phase = DungeonPressurePhase.Normal;
        int currentInstability = 0;
        int phaseElapsedTicks = 0;
        int totalElapsedTicks = 0;

        // Step only 30 seconds (< 60s min interval)
        for (int i = 0; i < 30 * 60; i++)
        {
            DungeonPressureClock.Step(
                ref remainingTicks,
                ref collapseRemainingTicks,
                ref state,
                ref phase,
                ref currentInstability,
                ref phaseElapsedTicks,
                ref totalElapsedTicks,
                isRaidInProgress: true,
                isRaidClosingOrFinished: false,
                reinforcementsThresholdSecs: 300,
                criticalPressureThresholdSecs: 120,
                collapseDurationSecs: 120,
                totalDurationSecs: 900,
                instabilityThreshold: 100,
                minIntervalSecs: 60,
                minCollapseStartElapsedSecs: 480,
                deltaTime: DeltaTime);
        }

        // Instability reaches and exceeds threshold
        currentInstability = 150;

        DungeonPressureClock.Step(
            ref remainingTicks,
            ref collapseRemainingTicks,
            ref state,
            ref phase,
            ref currentInstability,
            ref phaseElapsedTicks,
            ref totalElapsedTicks,
            isRaidInProgress: true,
            isRaidClosingOrFinished: false,
            reinforcementsThresholdSecs: 300,
            criticalPressureThresholdSecs: 120,
            collapseDurationSecs: 120,
            totalDurationSecs: 900,
            instabilityThreshold: 100,
            minIntervalSecs: 60,
            minCollapseStartElapsedSecs: 480,
            deltaTime: DeltaTime);

        // Min interval not met -> cannot advance, saturates at threshold cap
        Assert.AreEqual(DungeonPressurePhase.Normal, phase);
        Assert.AreEqual(100, currentInstability, "Instability must saturate at cap while awaiting minimum interval.");

        // Step until min interval is satisfied (remaining 29 seconds and 59 ticks)
        int ticksToReach60s = (60 * 60) - phaseElapsedTicks;
        for (int i = 0; i < ticksToReach60s; i++)
        {
            DungeonPressureClock.Step(
                ref remainingTicks,
                ref collapseRemainingTicks,
                ref state,
                ref phase,
                ref currentInstability,
                ref phaseElapsedTicks,
                ref totalElapsedTicks,
                isRaidInProgress: true,
                isRaidClosingOrFinished: false,
                reinforcementsThresholdSecs: 300,
                criticalPressureThresholdSecs: 120,
                collapseDurationSecs: 120,
                totalDurationSecs: 900,
                instabilityThreshold: 100,
                minIntervalSecs: 60,
                minCollapseStartElapsedSecs: 480,
                deltaTime: DeltaTime);
        }

        // Once min interval is reached with instability at cap, it advances!
        Assert.AreEqual(DungeonPressurePhase.Reinforcements, phase);
        Assert.AreEqual(0, currentInstability);
        Assert.AreEqual(0, phaseElapsedTicks);
    }

    [Test]
    public void Step_CollapsePhase_BlockedBeforeEightMinutes_EvenIfInstabilityThresholdSaturated()
    {
        int remainingTicks = 120 * 60;
        int collapseRemainingTicks = 0;
        DungeonPressureState state = DungeonPressureState.Running;
        DungeonPressurePhase phase = DungeonPressurePhase.CriticalPressure;
        int currentInstability = 200;
        int phaseElapsedTicks = 70 * 60; // 70s (> 60s min interval)
        int totalElapsedTicks = 300 * 60; // 5 min (< 480s / 8 min minimum collapse start)

        DungeonPressureClock.Step(
            ref remainingTicks,
            ref collapseRemainingTicks,
            ref state,
            ref phase,
            ref currentInstability,
            ref phaseElapsedTicks,
            ref totalElapsedTicks,
            isRaidInProgress: true,
            isRaidClosingOrFinished: false,
            reinforcementsThresholdSecs: 300,
            criticalPressureThresholdSecs: 120,
            collapseDurationSecs: 120,
            totalDurationSecs: 900,
            instabilityThreshold: 200,
            minIntervalSecs: 60,
            minCollapseStartElapsedSecs: 480, // 8:00
            deltaTime: DeltaTime);

        // Phase must NOT advance to Collapse before 8 minutes!
        Assert.AreEqual(DungeonPressurePhase.CriticalPressure, phase);
        Assert.AreEqual(200, currentInstability, "Instability should remain saturated at cap.");

        // Advance totalElapsedTicks to 480s (8:00)
        totalElapsedTicks = 480 * 60;

        DungeonPressureClock.Step(
            ref remainingTicks,
            ref collapseRemainingTicks,
            ref state,
            ref phase,
            ref currentInstability,
            ref phaseElapsedTicks,
            ref totalElapsedTicks,
            isRaidInProgress: true,
            isRaidClosingOrFinished: false,
            reinforcementsThresholdSecs: 300,
            criticalPressureThresholdSecs: 120,
            collapseDurationSecs: 120,
            totalDurationSecs: 900,
            instabilityThreshold: 200,
            minIntervalSecs: 60,
            minCollapseStartElapsedSecs: 480,
            deltaTime: DeltaTime);

        // Now that 8 minutes have elapsed, Collapse is triggered
        Assert.AreEqual(DungeonPressurePhase.Collapse, phase);
        Assert.AreEqual(0, currentInstability);
    }

    [Test]
    public void Step_AbsoluteClosure_NeverAdvanced_WhenCollapseTriggeredEarly()
    {
        int remainingTicks = 120 * 60;
        int collapseRemainingTicks = 0;
        DungeonPressureState state = DungeonPressureState.Running;
        DungeonPressurePhase phase = DungeonPressurePhase.CriticalPressure;
        int currentInstability = 200;
        int phaseElapsedTicks = 60 * 60;
        int totalElapsedTicks = 480 * 60; // Exactly 8:00

        // Total duration = 900s, Collapse duration = 120s -> Total raid closure = 1020s (17:00).
        DungeonPressureClock.Step(
            ref remainingTicks,
            ref collapseRemainingTicks,
            ref state,
            ref phase,
            ref currentInstability,
            ref phaseElapsedTicks,
            ref totalElapsedTicks,
            isRaidInProgress: true,
            isRaidClosingOrFinished: false,
            reinforcementsThresholdSecs: 300,
            criticalPressureThresholdSecs: 120,
            collapseDurationSecs: 120,
            totalDurationSecs: 900,
            instabilityThreshold: 200,
            minIntervalSecs: 60,
            minCollapseStartElapsedSecs: 480,
            deltaTime: DeltaTime);

        Assert.AreEqual(DungeonPressurePhase.Collapse, phase);
        // Absolute closure at 1020s. Elapsed is 480s + 1 tick.
        // Expected remaining collapse seconds = 1020 - (480 + 1/60) = 539.9833s (~32399 ticks).
        int expectedRemainingTicks = (1020 * 60) - totalElapsedTicks;
        Assert.AreEqual(expectedRemainingTicks, collapseRemainingTicks);

        // Simulate through the entire extended collapse period
        while (collapseRemainingTicks > 1)
        {
            DungeonPressureClock.Step(
                ref remainingTicks,
                ref collapseRemainingTicks,
                ref state,
                ref phase,
                ref currentInstability,
                ref phaseElapsedTicks,
                ref totalElapsedTicks,
                isRaidInProgress: true,
                isRaidClosingOrFinished: false,
                reinforcementsThresholdSecs: 300,
                criticalPressureThresholdSecs: 120,
                collapseDurationSecs: 120,
                totalDurationSecs: 900,
                instabilityThreshold: 200,
                minIntervalSecs: 60,
                minCollapseStartElapsedSecs: 480,
                deltaTime: DeltaTime);
        }

        Assert.AreEqual(1, collapseRemainingTicks);
        Assert.AreEqual(DungeonPressureState.Running, state);

        // Final tick reaches absolute closure
        DungeonPressureClock.Step(
            ref remainingTicks,
            ref collapseRemainingTicks,
            ref state,
            ref phase,
            ref currentInstability,
            ref phaseElapsedTicks,
            ref totalElapsedTicks,
            isRaidInProgress: true,
            isRaidClosingOrFinished: false,
            reinforcementsThresholdSecs: 300,
            criticalPressureThresholdSecs: 120,
            collapseDurationSecs: 120,
            totalDurationSecs: 900,
            instabilityThreshold: 200,
            minIntervalSecs: 60,
            minCollapseStartElapsedSecs: 480,
            deltaTime: DeltaTime);

        Assert.AreEqual(0, collapseRemainingTicks);
        Assert.AreEqual(DungeonPressureState.Stopped, state);
        Assert.AreEqual(1020 * 60, totalElapsedTicks, "Dungeon must close at exactly 17:00 (1020 seconds) regardless of early collapse.");
    }

    [Test]
    public void DungeonPressureConfig_EnemyDefeatPoints_ConfiguredCorrectly()
    {
        var config = CreateTestConfig();

        Assert.AreEqual(1, config.GetEnemyPoints(CreatureTier.Ordinary, EnemyPopulationOrigin.Bootstrap));
        Assert.AreEqual(5, config.GetEnemyPoints(CreatureTier.Elite, EnemyPopulationOrigin.Bootstrap));
        Assert.AreEqual(15, config.GetEnemyPoints(CreatureTier.Boss, EnemyPopulationOrigin.Bootstrap));

        // Reinforcement origin overrides creature tier
        Assert.AreEqual(2, config.GetEnemyPoints(CreatureTier.Ordinary, EnemyPopulationOrigin.Reinforcement));
        Assert.AreEqual(2, config.GetEnemyPoints(CreatureTier.Elite, EnemyPopulationOrigin.Reinforcement));
        Assert.AreEqual(2, config.GetEnemyPoints(CreatureTier.Boss, EnemyPopulationOrigin.Reinforcement));
    }

    [Test]
    public void DungeonPressureConfig_TreasurePoints_ConfiguredCorrectly()
    {
        var config = CreateTestConfig();

        Assert.AreEqual(10, config.GetTreasurePoints("ConventionalTreasure"));
        Assert.AreEqual(20, config.GetTreasurePoints("DivineTreasure"));
        Assert.AreEqual(25, config.GetTreasurePoints("CursedTreasure"));
        Assert.AreEqual(30, config.GetTreasurePoints("ChaosTreasure"));

        // Fallback for empty/null/unknown
        Assert.AreEqual(10, config.GetTreasurePoints(null));
        Assert.AreEqual(10, config.GetTreasurePoints(""));
        Assert.AreEqual(10, config.GetTreasurePoints("UnknownTreasureFamily"));
    }

    [Test]
    public void DungeonPressureConfig_Validation_RequiresValidInstabilityConfig()
    {
        var config = CreateTestConfig();
        Assert.IsTrue(config.Validate(out string error), error);

        // Test invalid min collapse start
        typeof(DungeonPressureConfig).GetField("_minCollapseStartElapsedSeconds", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, 0);
        Assert.IsFalse(config.Validate(out error));
        StringAssert.Contains("MinCollapseStartElapsedSeconds must be greater than 0", error);
    }

    [Test]
    public void Step_InstabilityAdvances_CollapseHeldUntilEightMinutes_AndClosesAt17Min()
    {
        // Defaults: totalDuration = 900s, reinforcementsThreshold = 300s, criticalThreshold = 120s, collapseDuration = 120s
        // Min collapse start = 480s (08:00). Total closure = 1020s (17:00).
        int remainingTicks = 900 * 60;
        int collapseRemainingTicks = 0;
        DungeonPressureState state = DungeonPressureState.Running;
        DungeonPressurePhase phase = DungeonPressurePhase.Normal;
        int currentInstability = 0;
        int phaseElapsedTicks = 0;
        int totalElapsedTicks = 0;

        // Step to 180s (3:00) in Normal
        for (int i = 0; i < 180 * 60; i++)
        {
            DungeonPressureClock.Step(
                ref remainingTicks,
                ref collapseRemainingTicks,
                ref state,
                ref phase,
                ref currentInstability,
                ref phaseElapsedTicks,
                ref totalElapsedTicks,
                isRaidInProgress: true,
                isRaidClosingOrFinished: false,
                reinforcementsThresholdSecs: 300,
                criticalPressureThresholdSecs: 120,
                collapseDurationSecs: 120,
                totalDurationSecs: 900,
                instabilityThreshold: 100,
                minIntervalSecs: 180,
                minCollapseStartElapsedSecs: 480,
                deltaTime: DeltaTime);
        }

        Assert.AreEqual(DungeonPressurePhase.Normal, phase);

        // Instability advance E0 -> E1 at 180s
        currentInstability = 100;
        DungeonPressureClock.Step(
            ref remainingTicks,
            ref collapseRemainingTicks,
            ref state,
            ref phase,
            ref currentInstability,
            ref phaseElapsedTicks,
            ref totalElapsedTicks,
            isRaidInProgress: true,
            isRaidClosingOrFinished: false,
            reinforcementsThresholdSecs: 300,
            criticalPressureThresholdSecs: 120,
            collapseDurationSecs: 120,
            totalDurationSecs: 900,
            instabilityThreshold: 100,
            minIntervalSecs: 180,
            minCollapseStartElapsedSecs: 480,
            deltaTime: DeltaTime);

        Assert.AreEqual(DungeonPressurePhase.Reinforcements, phase);

        // Step 120s more (totalElapsed = 300s / 5:00)
        for (int i = 0; i < 120 * 60; i++)
        {
            DungeonPressureClock.Step(
                ref remainingTicks,
                ref collapseRemainingTicks,
                ref state,
                ref phase,
                ref currentInstability,
                ref phaseElapsedTicks,
                ref totalElapsedTicks,
                isRaidInProgress: true,
                isRaidClosingOrFinished: false,
                reinforcementsThresholdSecs: 300,
                criticalPressureThresholdSecs: 120,
                collapseDurationSecs: 120,
                totalDurationSecs: 900,
                instabilityThreshold: 100,
                minIntervalSecs: 120,
                minCollapseStartElapsedSecs: 480,
                deltaTime: DeltaTime);
        }

        Assert.AreEqual(DungeonPressurePhase.Reinforcements, phase);

        // Instability advance E1 -> E2 at 300s
        currentInstability = 100;
        DungeonPressureClock.Step(
            ref remainingTicks,
            ref collapseRemainingTicks,
            ref state,
            ref phase,
            ref currentInstability,
            ref phaseElapsedTicks,
            ref totalElapsedTicks,
            isRaidInProgress: true,
            isRaidClosingOrFinished: false,
            reinforcementsThresholdSecs: 300,
            criticalPressureThresholdSecs: 120,
            collapseDurationSecs: 120,
            totalDurationSecs: 900,
            instabilityThreshold: 100,
            minIntervalSecs: 120,
            minCollapseStartElapsedSecs: 480,
            deltaTime: DeltaTime);

        Assert.AreEqual(DungeonPressurePhase.CriticalPressure, phase);

        // Instability is already at the cap, so only the 08:00 minimum Collapse start can hold the advance.
        currentInstability = 100;

        // Now step 120s more (totalElapsed = 420s = 07:00)
        for (int i = 0; i < 120 * 60; i++)
        {
            DungeonPressureClock.Step(
                ref remainingTicks,
                ref collapseRemainingTicks,
                ref state,
                ref phase,
                ref currentInstability,
                ref phaseElapsedTicks,
                ref totalElapsedTicks,
                isRaidInProgress: true,
                isRaidClosingOrFinished: false,
                reinforcementsThresholdSecs: 300,
                criticalPressureThresholdSecs: 120,
                collapseDurationSecs: 120,
                totalDurationSecs: 900,
                instabilityThreshold: 100,
                minIntervalSecs: 60,
                minCollapseStartElapsedSecs: 480,
                deltaTime: DeltaTime);
        }

        // At 420s (7:00), instability is saturated and the minimum interval is met, but totalElapsed < 480s.
        // MUST REMAIN IN CRITICAL PRESSURE with instability held at the cap!
        Assert.AreEqual(DungeonPressurePhase.CriticalPressure, phase, "At 420s (07:00), phase must remain CriticalPressure because minCollapseStart (480s / 08:00) has not been reached.");
        Assert.AreEqual(100, currentInstability, "Instability must stay saturated at the cap while waiting for minCollapseStart.");
        Assert.AreEqual((900 * 60) - totalElapsedTicks, remainingTicks, "Remaining ticks stay anchored to the expedition start and are not reset by the instability advances.");

        // Step 59 seconds more (to 479s)
        for (int i = 0; i < 59 * 60; i++)
        {
            DungeonPressureClock.Step(
                ref remainingTicks,
                ref collapseRemainingTicks,
                ref state,
                ref phase,
                ref currentInstability,
                ref phaseElapsedTicks,
                ref totalElapsedTicks,
                isRaidInProgress: true,
                isRaidClosingOrFinished: false,
                reinforcementsThresholdSecs: 300,
                criticalPressureThresholdSecs: 120,
                collapseDurationSecs: 120,
                totalDurationSecs: 900,
                instabilityThreshold: 100,
                minIntervalSecs: 60,
                minCollapseStartElapsedSecs: 480,
                deltaTime: DeltaTime);
        }

        Assert.AreEqual(DungeonPressurePhase.CriticalPressure, phase, "At 479s, phase must still remain CriticalPressure.");

        // Step remaining ticks to reach 480s (08:00)
        int ticksTo480 = (480 * 60) - totalElapsedTicks;
        for (int i = 0; i < ticksTo480; i++)
        {
            DungeonPressureClock.Step(
                ref remainingTicks,
                ref collapseRemainingTicks,
                ref state,
                ref phase,
                ref currentInstability,
                ref phaseElapsedTicks,
                ref totalElapsedTicks,
                isRaidInProgress: true,
                isRaidClosingOrFinished: false,
                reinforcementsThresholdSecs: 300,
                criticalPressureThresholdSecs: 120,
                collapseDurationSecs: 120,
                totalDurationSecs: 900,
                instabilityThreshold: 100,
                minIntervalSecs: 60,
                minCollapseStartElapsedSecs: 480,
                deltaTime: DeltaTime);
        }

        // Now that totalElapsed >= 480s, Collapse starts!
        Assert.AreEqual(DungeonPressurePhase.Collapse, phase, "At 480s (08:00), Collapse phase must begin.");

        // And verify absolute closure still arrives at exactly 1020s (17:00)
        while (collapseRemainingTicks > 0)
        {
            DungeonPressureClock.Step(
                ref remainingTicks,
                ref collapseRemainingTicks,
                ref state,
                ref phase,
                ref currentInstability,
                ref phaseElapsedTicks,
                ref totalElapsedTicks,
                isRaidInProgress: true,
                isRaidClosingOrFinished: false,
                reinforcementsThresholdSecs: 300,
                criticalPressureThresholdSecs: 120,
                collapseDurationSecs: 120,
                totalDurationSecs: 900,
                instabilityThreshold: 100,
                minIntervalSecs: 60,
                minCollapseStartElapsedSecs: 480,
                deltaTime: DeltaTime);
        }

        Assert.AreEqual(DungeonPressureState.Stopped, state);
        Assert.AreEqual(1020 * 60, totalElapsedTicks, "Raid must close at exactly 1020s (17:00).");
    }

    [Test]
    public void Step_InstabilityAdvancesToReinforcements_KeepsLaterMilestonesAnchoredToRaidStart()
    {
        var run = new ClockRun();

        // Reach the minimum interval of the current phase, then saturate instability: E0 -> E1 at ~01:00.
        run.StepTicks(MinIntervalSecs * TicksPerSecond);
        Assert.AreEqual(DungeonPressurePhase.Normal, run.Phase);

        run.CurrentInstability = InstabilityThreshold;
        run.StepTicks(1);

        Assert.AreEqual(DungeonPressurePhase.Reinforcements, run.Phase);
        Assert.AreEqual(TotalTicks - run.TotalElapsedTicks, run.RemainingTicks, "The countdown to the natural Collapse must stay anchored to the expedition start.");

        // No more instability: E2 keeps its Doc 20 moment (total - critical = 780 s elapsed).
        int e2Tick = run.StepUntilPhaseChange(TotalTicks);
        Assert.AreEqual(DungeonPressurePhase.CriticalPressure, run.Phase);
        Assert.That(e2Tick, Is.InRange(780 * TicksPerSecond, (780 * TicksPerSecond) + 1), "E2 must start at 13:00 elapsed, not relative to the instability advance.");

        // E3 keeps its Doc 20 moment (total = 900 s elapsed).
        int e3Tick = run.StepUntilPhaseChange(TotalTicks);
        Assert.AreEqual(DungeonPressurePhase.Collapse, run.Phase);
        Assert.AreEqual(TotalTicks, e3Tick, "E3 must start at 15:00 elapsed, not relative to the instability advance.");

        // Absolute closure stays at total + collapse = 1020 s elapsed.
        Assert.AreEqual(CollapseSecs * TicksPerSecond, run.CollapseRemainingTicks);
        run.StepTicks(run.CollapseRemainingTicks);

        Assert.AreEqual(DungeonPressureState.Stopped, run.State);
        Assert.AreEqual((TotalSecs + CollapseSecs) * TicksPerSecond, run.TotalElapsedTicks, "The raid must close at exactly 17:00.");
    }

    [Test]
    public void Step_InstabilityAdvancesTwoPhases_CollapseStillStartsAtTotalDuration()
    {
        var run = new ClockRun();

        // E0 -> E1 by instability once the minimum interval of E0 has elapsed.
        run.StepTicks(MinIntervalSecs * TicksPerSecond);
        run.CurrentInstability = InstabilityThreshold;
        run.StepTicks(1);
        Assert.AreEqual(DungeonPressurePhase.Reinforcements, run.Phase);

        // E1 -> E2 by instability once the minimum interval of E1 (measured from the start of E1) has elapsed.
        run.StepTicks(MinIntervalSecs * TicksPerSecond);
        Assert.AreEqual(DungeonPressurePhase.Reinforcements, run.Phase);

        run.CurrentInstability = InstabilityThreshold;
        run.StepTicks(1);

        Assert.AreEqual(DungeonPressurePhase.CriticalPressure, run.Phase);
        Assert.AreEqual(TotalTicks - run.TotalElapsedTicks, run.RemainingTicks, "Two instability advances must not move the countdown to the natural Collapse.");

        // No more instability: Collapse starts at total (900 s elapsed), not right after the second advance.
        int e3Tick = run.StepUntilPhaseChange(TotalTicks);
        Assert.AreEqual(DungeonPressurePhase.Collapse, run.Phase);
        Assert.AreEqual(TotalTicks, e3Tick, "E3 must start at 15:00 elapsed.");

        run.StepTicks(run.CollapseRemainingTicks);

        Assert.AreEqual(DungeonPressureState.Stopped, run.State);
        Assert.AreEqual((TotalSecs + CollapseSecs) * TicksPerSecond, run.TotalElapsedTicks, "The raid must close at exactly 17:00.");
    }

    [Test]
    public void Step_CopiedReplicatedState_ContinuesIdenticallyAfterInstabilityAdvance()
    {
        // The clock is a pure function of the seven replicated values (no hidden state), which is what
        // Host Migration relies on when a new Host restores them. Run past an instability advance,
        // copy the values into a second set and step both sets in lockstep to the closure.
        var original = new ClockRun();
        original.StepTicks(MinIntervalSecs * TicksPerSecond);
        original.CurrentInstability = InstabilityThreshold;
        original.StepTicks(1);
        original.StepTicks(120 * TicksPerSecond);

        Assert.AreEqual(DungeonPressurePhase.Reinforcements, original.Phase);
        Assert.AreEqual(TotalTicks - original.TotalElapsedTicks, original.RemainingTicks, "The replicated countdown must still be anchored to the expedition start after the advance.");

        var restored = new ClockRun();
        restored.CopyStateFrom(original);

        const int secondAdvanceTick = 600; // A second instability advance happens after the copy, on both sets.
        int ticksToClosure = ((TotalSecs + CollapseSecs) * TicksPerSecond) - original.TotalElapsedTicks;
        for (int i = 0; i < ticksToClosure; i++)
        {
            if (i == secondAdvanceTick)
            {
                original.CurrentInstability = InstabilityThreshold;
                restored.CurrentInstability = InstabilityThreshold;
            }

            original.StepTicks(1);
            restored.StepTicks(1);

            if (!original.HasSameStateAs(restored))
            {
                Assert.Fail($"Replicated state diverged {i + 1} ticks after the copy. Original: {original}. Restored: {restored}.");
            }
        }

        Assert.AreEqual(DungeonPressureState.Stopped, original.State);
        Assert.AreEqual(DungeonPressureState.Stopped, restored.State);
        Assert.AreEqual((TotalSecs + CollapseSecs) * TicksPerSecond, restored.TotalElapsedTicks);
    }

    [Test]
    public void Step_TimerReachesZeroBeforeMinCollapseStart_HoldsCriticalPressureUntilEightMinutes()
    {
        // A configuration whose natural Collapse (400 s) is earlier than the 480 s minimum Collapse start. No instability at all.
        const int shortTotalSecs = 400;
        const int longCollapseSecs = 200;
        var run = new ClockRun
        {
            TotalDurationSecs = shortTotalSecs,
            CollapseDurationSecs = longCollapseSecs,
            RemainingTicks = shortTotalSecs * TicksPerSecond,
        };

        // The countdown reaches 0 at exactly 400 s elapsed, but the phase is still CriticalPressure.
        run.StepTicks((shortTotalSecs * TicksPerSecond) - run.TotalElapsedTicks);
        Assert.AreEqual(shortTotalSecs * TicksPerSecond, run.TotalElapsedTicks);
        Assert.AreEqual(0, run.RemainingTicks, "The countdown must reach 0 at 400 s elapsed.");
        Assert.AreEqual(DungeonPressurePhase.CriticalPressure, run.Phase, "Collapse must be held at 400 s because minCollapseStart (480 s / 08:00) has not been reached.");
        Assert.AreEqual(0, run.CollapseRemainingTicks);

        // Still held on the last tick before 480 s, with the countdown staying at 0.
        run.StepTicks((MinCollapseStartSecs * TicksPerSecond) - 1 - run.TotalElapsedTicks);
        Assert.AreEqual((MinCollapseStartSecs * TicksPerSecond) - 1, run.TotalElapsedTicks);
        Assert.AreEqual(DungeonPressurePhase.CriticalPressure, run.Phase, "Collapse must still be held on the last tick before 08:00.");
        Assert.AreEqual(0, run.RemainingTicks);
        Assert.AreEqual(0, run.CollapseRemainingTicks);

        // Collapse starts at 480 s elapsed, with the closure anchored to total + collapse = 600 s.
        run.StepTicks(1);
        Assert.AreEqual(DungeonPressurePhase.Collapse, run.Phase, "Collapse must start at 08:00 elapsed.");
        Assert.AreEqual(MinCollapseStartSecs * TicksPerSecond, run.TotalElapsedTicks);
        Assert.AreEqual(((shortTotalSecs + longCollapseSecs) * TicksPerSecond) - run.TotalElapsedTicks, run.CollapseRemainingTicks);

        // The absolute closure is neither advanced nor delayed: Stopped at exactly 600 s elapsed.
        run.StepTicks(run.CollapseRemainingTicks);
        Assert.AreEqual(DungeonPressureState.Stopped, run.State);
        Assert.AreEqual((shortTotalSecs + longCollapseSecs) * TicksPerSecond, run.TotalElapsedTicks);
    }

    /// <summary>
    /// The seven replicated clock values, stepped with the configuration these tests share
    /// (900 s total by default, 300 s / 120 s thresholds, 120 s Collapse by default, 100 instability, 60 s minimum interval, 480 s minimum Collapse start).
    /// </summary>
    private sealed class ClockRun
    {
        public int TotalDurationSecs = TotalSecs;
        public int CollapseDurationSecs = CollapseSecs;
        public int RemainingTicks = TotalTicks;
        public int CollapseRemainingTicks;
        public DungeonPressureState State = DungeonPressureState.Running;
        public DungeonPressurePhase Phase = DungeonPressurePhase.Normal;
        public int CurrentInstability;
        public int PhaseElapsedTicks;
        public int TotalElapsedTicks;

        public void StepTicks(int ticks)
        {
            for (int i = 0; i < ticks; i++)
            {
                DungeonPressureClock.Step(
                    ref RemainingTicks,
                    ref CollapseRemainingTicks,
                    ref State,
                    ref Phase,
                    ref CurrentInstability,
                    ref PhaseElapsedTicks,
                    ref TotalElapsedTicks,
                    isRaidInProgress: true,
                    isRaidClosingOrFinished: false,
                    reinforcementsThresholdSecs: ReinforcementsSecs,
                    criticalPressureThresholdSecs: CriticalSecs,
                    collapseDurationSecs: CollapseDurationSecs,
                    totalDurationSecs: TotalDurationSecs,
                    instabilityThreshold: InstabilityThreshold,
                    minIntervalSecs: MinIntervalSecs,
                    minCollapseStartElapsedSecs: MinCollapseStartSecs,
                    deltaTime: DeltaTime);
            }
        }

        /// <summary>Steps one tick at a time until the phase changes and returns the elapsed ticks at that moment, or -1 if it never changes.</summary>
        public int StepUntilPhaseChange(int maxTicks)
        {
            DungeonPressurePhase initialPhase = Phase;
            for (int i = 0; i < maxTicks; i++)
            {
                StepTicks(1);
                if (Phase != initialPhase)
                {
                    return TotalElapsedTicks;
                }
            }

            return -1;
        }

        public void CopyStateFrom(ClockRun source)
        {
            RemainingTicks = source.RemainingTicks;
            CollapseRemainingTicks = source.CollapseRemainingTicks;
            State = source.State;
            Phase = source.Phase;
            CurrentInstability = source.CurrentInstability;
            PhaseElapsedTicks = source.PhaseElapsedTicks;
            TotalElapsedTicks = source.TotalElapsedTicks;
        }

        public bool HasSameStateAs(ClockRun other)
        {
            return RemainingTicks == other.RemainingTicks
                && CollapseRemainingTicks == other.CollapseRemainingTicks
                && State == other.State
                && Phase == other.Phase
                && CurrentInstability == other.CurrentInstability
                && PhaseElapsedTicks == other.PhaseElapsedTicks
                && TotalElapsedTicks == other.TotalElapsedTicks;
        }

        public override string ToString()
        {
            return $"remaining={RemainingTicks}, collapseRemaining={CollapseRemainingTicks}, state={State}, phase={Phase}, instability={CurrentInstability}, phaseElapsed={PhaseElapsedTicks}, totalElapsed={TotalElapsedTicks}";
        }
    }
}
