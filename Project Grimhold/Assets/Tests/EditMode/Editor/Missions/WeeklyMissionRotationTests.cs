using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Missions
{
    public sealed class WeeklyMissionRotationTests
    {
        private readonly List<UnityEngine.Object> _created = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = _created.Count - 1; i >= 0; i--)
            {
                if (_created[i] != null) UnityEngine.Object.DestroyImmediate(_created[i]);
            }
            _created.Clear();
        }

        private List<MissionDefinition> BuildProvisionalWeeklyPool()
        {
            var pool = new List<MissionDefinition>();
            for (int i = 1; i <= 9; i++)
            {
                var def = ScriptableObject.CreateInstance<MissionDefinition>();
                typeof(MissionDefinition)
                    .GetField("_id", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    ?.SetValue(def, $"SEM_{i:D3}");
                def.Title = $"Weekly {i}";
                def.Type = MissionType.Semanal;
                def.RankRequired = MissionRank.E;
                def.Phases.Add(new PhaseDefinition
                {
                    Objectives = new List<ObjectiveDefinition>
                    {
                        new ObjectiveDefinition
                        {
                            Family = ObjectiveFamily.EliminacionPvE,
                            Condition = new ObjectiveCondition { RequiredAmount = 5 }
                        }
                    }
                });
                _created.Add(def);
                pool.Add(def);
            }
            return pool;
        }

        [Test]
        public void ComputeWindow_UsesFixedMondayUtcReset_AndComputesMidCycleRemainingTime()
        {
            var config = WeeklyMissionRotationConfig.Default;
            var wednesdayMidCycle = new DateTimeOffset(2026, 12, 9, 15, 30, 0, TimeSpan.Zero);

            WeeklyRotationWindow window = WeeklyMissionRotationEngine.ComputeWindow(wednesdayMidCycle, config);

            Assert.That(window.WindowId, Is.EqualTo("2026-12-07T00:00Z"));
            Assert.That(window.StartUtc, Is.EqualTo(new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero)));
            Assert.That(window.NextResetUtc, Is.EqualTo(new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero)));

            TimeSpan remaining = window.GetRemainingTime(wednesdayMidCycle);
            Assert.That(remaining, Is.EqualTo(new TimeSpan(4, 8, 30, 0)));

            // Exact rollover boundary moves cleanly into the next Monday 00:00 UTC cycle
            WeeklyRotationWindow rolled = WeeklyMissionRotationEngine.ComputeWindow(window.NextResetUtc, config);
            Assert.That(rolled.WindowId, Is.EqualTo("2026-12-14T00:00Z"));
            Assert.That(rolled.GetRemainingTime(window.NextResetUtc), Is.EqualTo(TimeSpan.FromDays(7)));
        }

        [Test]
        public void SelectWeeklyMissions_PicksSevenFromNine_MatchesBackendHashParity()
        {
            List<MissionDefinition> pool = BuildProvisionalWeeklyPool();
            WeeklyRotationWindow window = WeeklyMissionRotationEngine.ComputeWindow(
                new DateTimeOffset(2026, 12, 9, 15, 30, 0, TimeSpan.Zero),
                WeeklyMissionRotationConfig.Default);

            // Parity with backend WeeklyMissionRotationService.fnv1a32
            Assert.That(
                WeeklyMissionRotationEngine.ComputeStableHash("weekly:2026-12-07T00:00Z:SEM_001"),
                Is.EqualTo(3588506109u));
            Assert.That(
                WeeklyMissionRotationEngine.ComputeStableHash("weekly:2026-12-07T00:00Z:SEM_009"),
                Is.EqualTo(3454285157u));

            List<MissionDefinition> selected = WeeklyMissionRotationEngine.SelectWeeklyMissions(
                pool, window, WeeklyMissionRotationConfig.Default);

            Assert.That(selected.Count, Is.EqualTo(7));
            Assert.That(selected.Select(m => m.Id).Distinct().Count(), Is.EqualTo(7));
            CollectionAssert.AreEqual(
                new[] { "SEM_008", "SEM_009", "SEM_006", "SEM_007", "SEM_004", "SEM_005", "SEM_002" },
                selected.Select(m => m.Id).ToArray());
        }

        [Test]
        public void ConfigurableParameters_ChangeScheduleAndSelectionCountWithoutCodeChange()
        {
            List<MissionDefinition> pool = BuildProvisionalWeeklyPool();
            var customConfig = new WeeklyMissionRotationConfig(
                activeMissionCount: 5,
                resetDayOfWeekUtc: DayOfWeek.Wednesday,
                resetHourUtc: 14,
                resetMinuteUtc: 30,
                cycleDurationDays: 7);

            var justBeforeReset = new DateTimeOffset(2026, 12, 9, 14, 29, 59, TimeSpan.Zero);
            var justAtReset = new DateTimeOffset(2026, 12, 9, 14, 30, 0, TimeSpan.Zero);

            Assert.That(WeeklyMissionRotationEngine.ComputeWindow(justBeforeReset, customConfig).WindowId, Is.EqualTo("2026-12-02T14:30Z"));
            WeeklyRotationWindow current = WeeklyMissionRotationEngine.ComputeWindow(justAtReset, customConfig);
            Assert.That(current.WindowId, Is.EqualTo("2026-12-09T14:30Z"));

            List<MissionDefinition> selected = WeeklyMissionRotationEngine.SelectWeeklyMissions(pool, current, customConfig);
            Assert.That(selected.Count, Is.EqualTo(5));
        }
    }
}
