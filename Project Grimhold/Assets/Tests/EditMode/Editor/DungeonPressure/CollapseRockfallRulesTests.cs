#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.DungeonPressure
{
    public sealed class CollapseRockfallRulesTests
    {
        private const int WarningTicks = 30;
        private const int LingerTicks = 12;

        private readonly List<CollapseRockfallSelection> _selected = new();
        private readonly List<int> _playerOrder = new();

        [Test]
        public void AreRockfallsEnabled_OnlyInCollapse()
        {
            Assert.That(CollapseRockfallRules.AreRockfallsEnabled(DungeonPressurePhase.Normal), Is.False);
            Assert.That(CollapseRockfallRules.AreRockfallsEnabled(DungeonPressurePhase.Reinforcements), Is.False);
            Assert.That(CollapseRockfallRules.AreRockfallsEnabled(DungeonPressurePhase.CriticalPressure), Is.False);
            Assert.That(CollapseRockfallRules.AreRockfallsEnabled(DungeonPressurePhase.Collapse), Is.True);
        }

        [Test]
        public void Select_IsDeterministic_AndVariesWithWaveSequence()
        {
            var walls = Line(8, 10f);
            var floor = Grid(-10, 10);
            var players = new[] { new CollapseRockfallPlayer(7, Vector2.zero), new CollapseRockfallPlayer(3, new Vector2(8f, 2f)) };

            var first = Run(Settings(wave: 4, count: 3, weight: 0.5f), walls, floor, players);
            var second = Run(Settings(wave: 4, count: 3, weight: 0.5f), walls, floor, players);
            Assert.That(first, Is.EqualTo(second));
            Assert.That(first.Count, Is.EqualTo(3));

            bool anyDifference = false;
            for (int wave = 5; wave < 25 && !anyDifference; wave++)
            {
                anyDifference = !Run(Settings(wave: wave, count: 3, weight: 0.5f), walls, floor, players).Equals(first);
            }
            Assert.That(anyDifference, Is.True, "Different wave sequences must be able to place rockfalls differently.");
        }

        [Test]
        public void Select_WallWeightOne_PlacesOnlyWallRockfalls()
        {
            var result = Run(Settings(count: 3, weight: 1f), Line(5, 10f), Grid(-5, 5),
                new[] { new CollapseRockfallPlayer(1, Vector2.zero) });

            Assert.That(result.Count, Is.EqualTo(3));
            Assert.That(result.TrueForAll(s => s.Source == CollapseRockfallSource.Wall), Is.True);
        }

        [Test]
        public void Select_WallWeightZero_PlacesOnlyPlayerRockfalls()
        {
            var result = Run(Settings(count: 3, weight: 0f), Line(5, 10f), Grid(-5, 5),
                new[] { new CollapseRockfallPlayer(1, Vector2.zero) });

            Assert.That(result.Count, Is.EqualTo(3));
            Assert.That(result.TrueForAll(s => s.Source == CollapseRockfallSource.Player), Is.True);
        }

        [Test]
        public void Select_MixedWeight_ProducesBothSourcesAcrossWaves()
        {
            bool sawWall = false;
            bool sawPlayer = false;
            for (int wave = 0; wave < 30; wave++)
            {
                foreach (CollapseRockfallSelection s in Run(Settings(wave: wave, count: 1, weight: 0.5f),
                             Line(5, 10f), Grid(-5, 5), new[] { new CollapseRockfallPlayer(1, Vector2.zero) }))
                {
                    sawWall |= s.Source == CollapseRockfallSource.Wall;
                    sawPlayer |= s.Source == CollapseRockfallSource.Player;
                }
            }

            Assert.That(sawWall && sawPlayer, Is.True);
        }

        [Test]
        public void Select_FallsBackToOtherSource_WhenChosenSourceHasNoCandidates()
        {
            var players = new[] { new CollapseRockfallPlayer(1, Vector2.zero) };

            var wallPreferredNoWalls = Run(Settings(count: 2, weight: 1f), new List<Vector2>(), Grid(-5, 5), players);
            Assert.That(wallPreferredNoWalls.Count, Is.EqualTo(2));
            Assert.That(wallPreferredNoWalls.TrueForAll(s => s.Source == CollapseRockfallSource.Player), Is.True);

            var playerPreferredNoPlayers = Run(Settings(count: 2, weight: 0f), Line(5, 10f), Grid(-5, 5), new CollapseRockfallPlayer[0]);
            Assert.That(playerPreferredNoPlayers.Count, Is.EqualTo(2));
            Assert.That(playerPreferredNoPlayers.TrueForAll(s => s.Source == CollapseRockfallSource.Wall), Is.True);

            var neither = Run(Settings(count: 2, weight: 0.5f), new List<Vector2>(), Grid(-5, 5), new CollapseRockfallPlayer[0]);
            Assert.That(neither, Is.Empty);
        }

        [Test]
        public void Select_KeepsMinSpacingBetweenRockfallsSelectedInTheSameWave()
        {
            var walls = new List<Vector2> { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(2f, 0f), new Vector2(10f, 0f) };

            var result = Run(Settings(count: 4, weight: 1f, spacing: 3f), walls, new List<Vector2>(), new CollapseRockfallPlayer[0]);

            Assert.That(result.Count, Is.EqualTo(2), "Only one of the clustered anchors plus the distant one fit the spacing.");
            Assert.That((result[0].Position - result[1].Position).magnitude, Is.GreaterThanOrEqualTo(3f));
        }

        [Test]
        public void Select_KeepsMinSpacingFromActiveWarningRockfalls_IgnoringImpactAndInactive()
        {
            var walls = new List<Vector2> { new Vector2(0f, 0f), new Vector2(10f, 0f), new Vector2(20f, 0f), new Vector2(30f, 0f) };
            var active = new List<CollapseRockfallNetState>
            {
                new CollapseRockfallNetState { Stage = CollapseRockfallStage.Warning, Position = new Vector2(0.5f, 0f) },
                new CollapseRockfallNetState { Stage = CollapseRockfallStage.Impact, Position = new Vector2(10f, 0f) },
                new CollapseRockfallNetState { Stage = CollapseRockfallStage.Inactive, Position = new Vector2(20f, 0f) }
            };

            var result = Run(Settings(count: 8, weight: 1f, spacing: 3f), walls, new List<Vector2>(), new CollapseRockfallPlayer[0], active);

            Assert.That(result.Exists(s => s.Position == new Vector2(0f, 0f)), Is.False, "Too close to a Warning rockfall.");
            Assert.That(result.Exists(s => s.Position == new Vector2(10f, 0f)), Is.True, "Impact lingers harmlessly and does not block.");
            Assert.That(result.Exists(s => s.Position == new Vector2(20f, 0f)), Is.True);
            Assert.That(result.Exists(s => s.Position == new Vector2(30f, 0f)), Is.True);
        }

        [Test]
        public void Select_KeepsMinSpacingFromTelegraphAndEruptingRifts_IgnoringOtherRiftStages()
        {
            var walls = new List<Vector2> { new Vector2(0f, 0f), new Vector2(10f, 0f), new Vector2(20f, 0f), new Vector2(30f, 0f) };
            var riftStates = new List<CollapseRiftNetState>
            {
                new CollapseRiftNetState { Stage = CollapseRiftAuthoritativeStage.Telegraph },
                new CollapseRiftNetState { Stage = CollapseRiftAuthoritativeStage.Erupting },
                new CollapseRiftNetState { Stage = CollapseRiftAuthoritativeStage.Dormant },
                new CollapseRiftNetState { Stage = CollapseRiftAuthoritativeStage.Cooldown }
            };
            var riftPositions = new List<Vector2> { new Vector2(0.5f, 0f), new Vector2(10.5f, 0f), new Vector2(20f, 0f), new Vector2(30f, 0f) };

            var result = Run(Settings(count: 8, weight: 1f, spacing: 3f), walls, new List<Vector2>(), new CollapseRockfallPlayer[0],
                null, riftStates, riftPositions);

            Assert.That(result.Exists(s => s.Position == new Vector2(0f, 0f)), Is.False);
            Assert.That(result.Exists(s => s.Position == new Vector2(10f, 0f)), Is.False);
            Assert.That(result.Exists(s => s.Position == new Vector2(20f, 0f)), Is.True);
            Assert.That(result.Exists(s => s.Position == new Vector2(30f, 0f)), Is.True);
        }

        [Test]
        public void Select_NeverReturnsMoreThanRequestedCount_OrNegative()
        {
            var walls = Line(5, 10f);
            var floor = Grid(-5, 5);
            var players = new[] { new CollapseRockfallPlayer(1, Vector2.zero) };

            Assert.That(Run(Settings(count: 2, weight: 1f), walls, floor, players).Count, Is.EqualTo(2));
            Assert.That(Run(Settings(count: 0, weight: 1f), walls, floor, players), Is.Empty);
            Assert.That(Run(Settings(count: -3, weight: 1f), walls, floor, players), Is.Empty);
        }

        [Test]
        public void Select_WallRockfall_LandsExactlyOnTheSuppliedLandingPoint()
        {
            // The caller resolves landing points from the wall geometry (TryResolveWallLanding); selection adds no offset of its own.
            var landings = new List<Vector2> { new Vector2(10f, 8.5f) };

            var result = Run(Settings(count: 1, weight: 1f), landings, new List<Vector2>(), new CollapseRockfallPlayer[0]);

            Assert.That(result.Count, Is.EqualTo(1));
            Assert.That(result[0].Source, Is.EqualTo(CollapseRockfallSource.Wall));
            Assert.That(result[0].Position, Is.EqualTo(new Vector2(10f, 8.5f)));
        }

        [Test]
        public void TryResolveWallLanding_UsingRealPlacementGeometry_LandsOnTheFloorRowInFrontOfTheWall()
        {
            var grid = new WallOverFloorGrid(minX: 0, maxX: 24, floorFromY: -4, floorToY: 0, wallFromY: 1, wallToY: 9);
            var settings = new CollapseRiftPlacementSettings(0, 0, 3, 1, 3, 3, 1, 1, 2f, 2.5f, 0f, 0f);
            var floorPlacements = new List<CollapseRiftPlacement>();
            var wallPlacements = new List<CollapseRiftPlacement>();

            CollapseRiftPlacementService.GeneratePlacements(grid, settings, null, null, 1337, floorPlacements, wallPlacements);

            Assert.That(wallPlacements, Is.Not.Empty, "The real placement service must produce wall anchors on this grid.");
            foreach (CollapseRiftPlacement wall in wallPlacements)
            {
                Assert.That(CollapseRockfallRules.TryResolveWallLanding(grid, wall, out Vector2 landing), Is.True);

                Vector2 seam = grid.CellToWorldBottomLeft(wall.AnchorCell);
                var landingCell = new Vector2Int(Mathf.FloorToInt(landing.x), Mathf.FloorToInt(landing.y));
                Assert.That(grid.HasFloorTile(landingCell), Is.True, "Landing must be a floor cell.");
                Assert.That(grid.HasWallTile(landingCell), Is.False, "Landing must not be inside the wall rows.");
                Assert.That(grid.HasBlockingFloorOverlay(landingCell), Is.False);
                Assert.That(landing.y, Is.LessThan(seam.y), "Landing is in front of (south of) the floor/wall seam.");
                Assert.That(landing.y, Is.EqualTo(seam.y - 0.5f).Within(1e-4f), "Landing is the centre of the floor row touching the seam.");
                Assert.That(landing.x, Is.EqualTo(wall.WorldPosition.x).Within(1e-4f));

                // Regression pin: the former fixed offset (anchor minus 1.0) put the impact centre inside the first wall row.
                Vector2 legacy = wall.WorldPosition + Vector2.down * 1.0f;
                Assert.That(grid.HasWallTile(new Vector2Int(Mathf.FloorToInt(legacy.x), Mathf.FloorToInt(legacy.y))), Is.True);
            }
        }

        [Test]
        public void TryResolveWallLanding_ChecksBothNeighbouringCellsWhenTheAnchorSitsOnACellBoundary()
        {
            // x = 5.0 sits on the boundary of cells 4 and 5 (even wall width): both front cells must be walkable.
            var wall = new CollapseRiftPlacement(new Vector2(5f, 2.5f), new Vector2Int(4, 1), CollapseRiftSurfaceType.Wall, CollapseRiftBatch.Stage2Initial, 0f);

            var bothWalkable = new WallOverFloorGrid(0, 24, -4, 0, 1, 9);
            Assert.That(CollapseRockfallRules.TryResolveWallLanding(bothWalkable, wall, out Vector2 landing), Is.True);
            Assert.That(landing, Is.EqualTo(new Vector2(5f, 0.5f)));

            var rightBlocked = new WallOverFloorGrid(0, 24, -4, 0, 1, 9) { BlockedOverlayCell = new Vector2Int(5, 0) };
            Assert.That(CollapseRockfallRules.TryResolveWallLanding(rightBlocked, wall, out _), Is.False);

            var leftMissing = new WallOverFloorGrid(0, 24, -4, 0, 1, 9) { MissingFloorCell = new Vector2Int(4, 0) };
            Assert.That(CollapseRockfallRules.TryResolveWallLanding(leftMissing, wall, out _), Is.False);
        }

        [Test]
        public void TryResolveWallLanding_RejectsAFrontCellThatIsNotWalkableFloor_AndANullGrid()
        {
            var wall = new CollapseRiftPlacement(new Vector2(5.5f, 2.5f), new Vector2Int(4, 1), CollapseRiftSurfaceType.Wall, CollapseRiftBatch.Stage2Initial, 0f);

            var blocked = new WallOverFloorGrid(0, 24, -4, 0, 1, 9) { BlockedOverlayCell = new Vector2Int(5, 0) };
            Assert.That(CollapseRockfallRules.TryResolveWallLanding(blocked, wall, out _), Is.False);

            var open = new WallOverFloorGrid(0, 24, -4, 0, 1, 9);
            Assert.That(CollapseRockfallRules.TryResolveWallLanding(open, wall, out Vector2 landing), Is.True);
            Assert.That(landing, Is.EqualTo(new Vector2(5.5f, 0.5f)));

            Assert.That(CollapseRockfallRules.TryResolveWallLanding(null, wall, out _), Is.False);
        }

        [Test]
        public void Select_ExcludesWallAndPlayerLandingsInsideSanctuaryRadius_KeepsTheOthers()
        {
            var sanctuaries = new List<Vector2> { new Vector2(0f, 0f) };
            var walls = new List<Vector2> { new Vector2(1f, 0f), new Vector2(20f, 0f) };

            var wallOnly = Run(Settings(count: 4, weight: 1f, spacing: 3f), walls, new List<Vector2>(), new CollapseRockfallPlayer[0],
                exclusionCenters: sanctuaries, exclusionRadius: 4.5f);
            Assert.That(wallOnly.Count, Is.EqualTo(1));
            Assert.That(wallOnly[0].Position, Is.EqualTo(new Vector2(20f, 0f)));

            var floor = new List<Vector2> { new Vector2(2f, 0f), new Vector2(3f, 1f), new Vector2(4.4f, 0f), new Vector2(6f, 0f) };
            for (int wave = 0; wave < 20; wave++)
            {
                var result = Run(Settings(wave: wave, count: 3, weight: 0f, scatter: 10f, spacing: 3f), new List<Vector2>(), floor,
                    new[] { new CollapseRockfallPlayer(1, Vector2.zero) }, exclusionCenters: sanctuaries, exclusionRadius: 4.5f);
                Assert.That(result.Count, Is.EqualTo(1), "Only the cell outside the exclusion radius is eligible.");
                Assert.That(result[0].Position, Is.EqualTo(new Vector2(6f, 0f)));
            }
        }

        [Test]
        public void Select_WithAZeroExclusionRadius_ExcludesNothing()
        {
            var floor = Grid(-5, 5);
            var players = new[] { new CollapseRockfallPlayer(1, Vector2.zero) };
            var plain = Run(Settings(wave: 3, count: 3, weight: 0f, scatter: 4f), new List<Vector2>(), floor, players);
            var zeroRadius = Run(Settings(wave: 3, count: 3, weight: 0f, scatter: 4f), new List<Vector2>(), floor, players,
                exclusionCenters: new List<Vector2> { Vector2.zero }, exclusionRadius: 0f);
            Assert.That(zeroRadius, Is.EqualTo(plain), "A zero radius excludes nothing (same contract as the floor rift placement).");
        }

        [Test]
        public void Select_PlayerRockfall_StaysWithinScatterRadius_AndOnlyOnWalkableFloor()
        {
            var player = new Vector2(0f, 0f);
            var walkable = new List<Vector2>();
            foreach (Vector2 cell in Grid(-10, 10))
            {
                if (cell.x >= 0f)
                {
                    walkable.Add(cell);
                }
            }

            for (int wave = 0; wave < 20; wave++)
            {
                var result = Run(Settings(wave: wave, count: 3, weight: 0f, scatter: 3f), new List<Vector2>(), walkable,
                    new[] { new CollapseRockfallPlayer(1, player) });

                Assert.That(result, Is.Not.Empty);
                foreach (CollapseRockfallSelection s in result)
                {
                    Assert.That(walkable, Does.Contain(s.Position), "Must land on a walkable floor position.");
                    Assert.That((s.Position - player).magnitude, Is.LessThanOrEqualTo(3f));
                }
            }
        }

        [Test]
        public void Select_PlayerRockfall_SkipsPlayersWithoutWalkableFloorInRange()
        {
            var floor = new List<Vector2> { new Vector2(50f, 50f), new Vector2(51f, 50f) };
            var players = new[]
            {
                new CollapseRockfallPlayer(1, new Vector2(-100f, -100f)),
                new CollapseRockfallPlayer(2, new Vector2(50f, 50f))
            };

            var result = Run(Settings(count: 1, weight: 0f, scatter: 2f), new List<Vector2>(), floor, players);

            Assert.That(result.Count, Is.EqualTo(1));
            Assert.That((result[0].Position - new Vector2(50f, 50f)).magnitude, Is.LessThanOrEqualTo(2f));
        }

        [Test]
        public void Select_PlayerOrder_IsIndependentOfInputOrder()
        {
            var floor = Grid(-30, 30);
            var a = new CollapseRockfallPlayer(10, new Vector2(-20f, 0f));
            var b = new CollapseRockfallPlayer(20, new Vector2(0f, 0f));
            var c = new CollapseRockfallPlayer(30, new Vector2(20f, 0f));

            for (int wave = 0; wave < 10; wave++)
            {
                var forward = Run(Settings(wave: wave, count: 3, weight: 0f, scatter: 2f), new List<Vector2>(), floor, new[] { a, b, c });
                var shuffled = Run(Settings(wave: wave, count: 3, weight: 0f, scatter: 2f), new List<Vector2>(), floor, new[] { c, a, b });
                Assert.That(forward.Count, Is.EqualTo(3));
                Assert.That(shuffled, Is.EqualTo(forward));
            }
        }

        [Test]
        public void TryStart_EntersWarning_WithTimingFromDurations()
        {
            var state = default(CollapseRockfallNetState);

            bool started = CollapseRockfallRules.TryStart(ref state, 5, CollapseRockfallSource.Player, new Vector2(2f, 3f),
                100, WarningTicks, LingerTicks, false);

            Assert.That(started, Is.True);
            Assert.That(state.Stage, Is.EqualTo(CollapseRockfallStage.Warning));
            Assert.That(state.Source, Is.EqualTo(CollapseRockfallSource.Player));
            Assert.That(state.Sequence, Is.EqualTo(5));
            Assert.That(state.Position, Is.EqualTo(new Vector2(2f, 3f)));
            Assert.That(state.StartTick, Is.EqualTo(100));
            Assert.That(state.ImpactTick, Is.EqualTo(130));
            Assert.That(state.EndTick, Is.EqualTo(142));
        }

        [Test]
        public void TryStart_RejectsClosedOrOccupiedSlot_LeavingStateUnchanged()
        {
            var occupied = Started();
            CollapseRockfallNetState before = occupied;
            Assert.That(CollapseRockfallRules.TryStart(ref occupied, 9, CollapseRockfallSource.Wall, Vector2.one, 500, WarningTicks, LingerTicks, false), Is.False);
            AssertSameState(before, occupied);

            var free = default(CollapseRockfallNetState);
            Assert.That(CollapseRockfallRules.TryStart(ref free, 9, CollapseRockfallSource.Wall, Vector2.one, 500, WarningTicks, LingerTicks, true), Is.False);
            AssertSameState(default, free);
        }

        [Test]
        public void Step_SignalsImpactExactlyOnce_ThenEndsAfterLinger()
        {
            var state = Started();

            CollapseRockfallRules.Step(ref state, 129, out bool early);
            Assert.That(early, Is.False);
            Assert.That(state.Stage, Is.EqualTo(CollapseRockfallStage.Warning));

            CollapseRockfallRules.Step(ref state, 130, out bool impact);
            Assert.That(impact, Is.True);
            Assert.That(state.Stage, Is.EqualTo(CollapseRockfallStage.Impact));

            CollapseRockfallRules.Step(ref state, 131, out bool again);
            Assert.That(again, Is.False, "Impact must be signalled a single time.");
            CollapseRockfallRules.Step(ref state, 141, out bool lingering);
            Assert.That(lingering, Is.False);
            Assert.That(state.Stage, Is.EqualTo(CollapseRockfallStage.Impact));

            CollapseRockfallRules.Step(ref state, 142, out bool ended);
            Assert.That(ended, Is.False);
            Assert.That(state.Stage, Is.EqualTo(CollapseRockfallStage.Inactive));
            Assert.That(state.IsActive, Is.False);

            CollapseRockfallRules.Step(ref state, 143, out bool idle);
            Assert.That(idle, Is.False);
            Assert.That(state.Stage, Is.EqualTo(CollapseRockfallStage.Inactive));
        }

        [Test]
        public void ApplyAbsoluteClosure_CancelsWarning_ButLetsImpactLinger()
        {
            var warning = Started();
            CollapseRockfallRules.ApplyAbsoluteClosure(ref warning);
            Assert.That(warning.Stage, Is.EqualTo(CollapseRockfallStage.Inactive));
            CollapseRockfallRules.Step(ref warning, 130, out bool impactAfterCancel);
            Assert.That(impactAfterCancel, Is.False, "A cancelled warning never lands.");

            var impact = Started();
            CollapseRockfallRules.Step(ref impact, 130, out _);
            CollapseRockfallNetState before = impact;
            CollapseRockfallRules.ApplyAbsoluteClosure(ref impact);
            AssertSameState(before, impact);
            Assert.That(impact.Stage, Is.EqualTo(CollapseRockfallStage.Impact));
        }

        [Test]
        public void ApplyAbsoluteClosure_CancelsAWarningDueExactlyOnTheClosureTick()
        {
            // Doc 20 section 11: the impact would be a new functional start at the closure tick, so closure wins.
            var warning = Started();
            warning.ImpactTick = 130;
            CollapseRockfallRules.ApplyAbsoluteClosure(ref warning);

            Assert.That(warning.Stage, Is.EqualTo(CollapseRockfallStage.Inactive));
        }

        [Test]
        public void RearmOverdueWarning_RestartsTheFullWarning_SoNoImpactLandsWithoutItsWarning()
        {
            var state = Started(); // StartTick 100, ImpactTick 130, EndTick 142
            const int resumeTick = 400; // Host Migration recovery skipped many ticks.

            bool rearmed = CollapseRockfallRules.RearmOverdueWarning(ref state, resumeTick, WarningTicks, LingerTicks);

            Assert.That(rearmed, Is.True);
            Assert.That(state.Stage, Is.EqualTo(CollapseRockfallStage.Warning));
            Assert.That(state.StartTick, Is.EqualTo(resumeTick));
            Assert.That(state.ImpactTick, Is.EqualTo(resumeTick + WarningTicks));
            Assert.That(state.EndTick, Is.EqualTo(resumeTick + WarningTicks + LingerTicks));
            Assert.That(state.Sequence, Is.EqualTo(5));
            Assert.That(state.Source, Is.EqualTo(CollapseRockfallSource.Wall));
            Assert.That(state.Position, Is.EqualTo(new Vector2(1f, 1f)));

            CollapseRockfallRules.Step(ref state, resumeTick, out bool impactOnResume);
            Assert.That(impactOnResume, Is.False, "The resumed tick must not impact.");
            CollapseRockfallRules.Step(ref state, resumeTick + WarningTicks - 1, out bool impactEarly);
            Assert.That(impactEarly, Is.False);
            CollapseRockfallRules.Step(ref state, resumeTick + WarningTicks, out bool impactAfterWarning);
            Assert.That(impactAfterWarning, Is.True, "The impact lands only after the full re-armed warning.");
        }

        [Test]
        public void RearmOverdueWarning_LeavesOnTimeWarningsImpactsAndInactiveSlotsUntouched()
        {
            var onTime = Started();
            CollapseRockfallNetState before = onTime;
            Assert.That(CollapseRockfallRules.RearmOverdueWarning(ref onTime, 130, WarningTicks, LingerTicks), Is.False, "Due exactly now is on time.");
            AssertSameState(before, onTime);
            Assert.That(CollapseRockfallRules.RearmOverdueWarning(ref onTime, 105, WarningTicks, LingerTicks), Is.False);
            AssertSameState(before, onTime);

            var impact = Started();
            CollapseRockfallRules.Step(ref impact, 130, out _);
            CollapseRockfallNetState impactBefore = impact;
            Assert.That(CollapseRockfallRules.RearmOverdueWarning(ref impact, 500, WarningTicks, LingerTicks), Is.False);
            AssertSameState(impactBefore, impact);

            var inactive = default(CollapseRockfallNetState);
            Assert.That(CollapseRockfallRules.RearmOverdueWarning(ref inactive, 500, WarningTicks, LingerTicks), Is.False);
            AssertSameState(default, inactive);
        }

        [Test]
        public void Config_ValidateAcceptsDefaults_AndRejectsInvalidRockfallValues()
        {
            var defaults = ScriptableObject.CreateInstance<CollapseHazardConfig>();
            try
            {
                Assert.That(defaults.Validate(out string defaultError), Is.True, defaultError);
            }
            finally
            {
                Object.DestroyImmediate(defaults);
            }

            AssertInvalid("RockfallsPerWave", c => c.ConfigureForTests(null, rockfallsPerWave: -1));
            AssertInvalid("RockfallsPerWave", c => c.ConfigureForTests(null, rockfallsPerWave: CollapseRockfallRules.MaxRockfalls + 1));
            AssertInvalid("RockfallWarningSeconds", c => c.ConfigureForTests(null, rockfallWarningSeconds: 0f));
            AssertInvalid("RockfallRadius", c => c.ConfigureForTests(null, rockfallRadius: 0f));
            AssertInvalid("RockfallDamage", c => c.ConfigureForTests(null, rockfallDamage: -1f));
            AssertInvalid("RockfallDamage", c => c.ConfigureForTests(null, rockfallDamage: float.NaN));
            AssertInvalid("RockfallImpactLingerSeconds", c => c.ConfigureForTests(null, rockfallImpactLingerSeconds: 0f));
            AssertInvalid("RockfallWallSourceWeight", c => c.ConfigureForTests(null, rockfallWallSourceWeight: 1.1f));
            AssertInvalid("RockfallWallSourceWeight", c => c.ConfigureForTests(null, rockfallWallSourceWeight: -0.1f));
            AssertInvalid("RockfallPlayerScatterRadius", c => c.ConfigureForTests(null, rockfallPlayerScatterRadius: -1f));
            AssertInvalid("MinRockfallSpacing", c => c.ConfigureForTests(null, minRockfallSpacing: -1f));
        }

        [Test]
        public void Config_ConfigureForTests_DefaultsRockfallsOff_AndKeepsExistingFieldsUnchanged()
        {
            var config = ScriptableObject.CreateInstance<CollapseHazardConfig>();
            try
            {
                config.ConfigureForTests(null);

                Assert.That(config.RockfallsPerWave, Is.EqualTo(0));
                Assert.That(config.Validate(out string error), Is.True, error);
                Assert.That(config.EruptionRadius, Is.EqualTo(1.25f));
                Assert.That(config.EruptionDamage, Is.EqualTo(15f));
                Assert.That(config.EruptionKnockbackForce, Is.EqualTo(12f));
                Assert.That(config.TelegraphDurationSeconds, Is.EqualTo(0.5f));
                Assert.That(config.GlobalWaveWarningSeconds, Is.EqualTo(0.25f));
                Assert.That(config.CollapseWaveIntervalRange, Is.EqualTo(new Vector2(5f, 6f)));
                Assert.That(config.MaxTargetsPerQuery, Is.EqualTo(32));
            }
            finally
            {
                Object.DestroyImmediate(config);
            }
        }

        [Test]
        public void HazardId_ForRockfall_NeverCollidesWithForFloorRift()
        {
            var riftIds = new HashSet<int>();
            for (uint director = 0; director < 64; director++)
            {
                for (int i = 0; i < 256; i++)
                {
                    riftIds.Add(CollapseHazardIdUtility.ForFloorRift(director, i).Value);
                }
            }

            var rockfallIds = new HashSet<int>();
            for (uint director = 0; director < 64; director++)
            {
                for (int slot = 0; slot < CollapseRockfallRules.MaxRockfalls; slot++)
                {
                    int value = CollapseHazardIdUtility.ForRockfall(director, slot).Value;
                    Assert.That(value, Is.Negative, "Hazard ids live in the negative domain.");
                    Assert.That(riftIds.Contains(value), Is.False);
                    Assert.That(rockfallIds.Add(value), Is.True, "Rockfall ids must be unique per director and slot.");
                }
            }
        }

        [Test]
        public void WaveScheduler_ComputeNextWaveIntervalTicks_IsUnchangedForFixedInputs()
        {
            var critical = new Vector2(18f, 24f);
            var collapse = new Vector2(9f, 13f);
            const float dt = 1f / 60f;

            Assert.That(CollapseWaveScheduler.ComputeNextWaveIntervalTicks(DungeonPressurePhase.Collapse, critical, collapse, 1234, 0, dt), Is.EqualTo(675));
            Assert.That(CollapseWaveScheduler.ComputeNextWaveIntervalTicks(DungeonPressurePhase.Collapse, critical, collapse, 1234, 3, dt), Is.EqualTo(736));
            Assert.That(CollapseWaveScheduler.ComputeNextWaveIntervalTicks(DungeonPressurePhase.Collapse, critical, collapse, 1234, 7, dt), Is.EqualTo(635));
        }

        private static void AssertSameState(CollapseRockfallNetState expected, CollapseRockfallNetState actual)
        {
            Assert.That(actual.StageRaw, Is.EqualTo(expected.StageRaw));
            Assert.That(actual.SourceRaw, Is.EqualTo(expected.SourceRaw));
            Assert.That(actual.Sequence, Is.EqualTo(expected.Sequence));
            Assert.That(actual.StartTick, Is.EqualTo(expected.StartTick));
            Assert.That(actual.ImpactTick, Is.EqualTo(expected.ImpactTick));
            Assert.That(actual.EndTick, Is.EqualTo(expected.EndTick));
            Assert.That(actual.Position, Is.EqualTo(expected.Position));
        }

        private static void AssertInvalid(string expectedField, System.Action<CollapseHazardConfig> configure)
        {
            var config = ScriptableObject.CreateInstance<CollapseHazardConfig>();
            try
            {
                configure(config);
                Assert.That(config.Validate(out string error), Is.False, expectedField);
                Assert.That(error, Does.Contain(expectedField));
            }
            finally
            {
                Object.DestroyImmediate(config);
            }
        }

        private static CollapseRockfallNetState Started()
        {
            var state = default(CollapseRockfallNetState);
            Assert.That(CollapseRockfallRules.TryStart(ref state, 5, CollapseRockfallSource.Wall, new Vector2(1f, 1f), 100, WarningTicks, LingerTicks, false), Is.True);
            return state;
        }

        private static CollapseRockfallSelectionSettings Settings(
            int seed = 1, int wave = 0, int count = 1, float weight = 0.5f, float scatter = 4f, float spacing = 0f) =>
            new CollapseRockfallSelectionSettings(seed, wave, count, weight, scatter, spacing);

        private SelectionResult Run(
            CollapseRockfallSelectionSettings settings,
            List<Vector2> walls,
            List<Vector2> floor,
            CollapseRockfallPlayer[] players,
            List<CollapseRockfallNetState> activeRockfalls = null,
            List<CollapseRiftNetState> riftStates = null,
            List<Vector2> riftPositions = null,
            List<Vector2> exclusionCenters = null,
            float exclusionRadius = 0f)
        {
            CollapseRockfallRules.SelectRockfallPositions(
                settings, walls, floor, players,
                activeRockfalls ?? new List<CollapseRockfallNetState>(),
                riftStates ?? new List<CollapseRiftNetState>(),
                riftPositions ?? new List<Vector2>(),
                _selected, _playerOrder, exclusionCenters, exclusionRadius);
            return new SelectionResult(_selected);
        }

        private static List<Vector2> Line(int count, float spacing)
        {
            var list = new List<Vector2>(count);
            for (int i = 0; i < count; i++)
            {
                list.Add(new Vector2(i * spacing, 0f));
            }
            return list;
        }

        private static List<Vector2> Grid(int min, int max)
        {
            var list = new List<Vector2>();
            for (int x = min; x <= max; x++)
            {
                for (int y = min; y <= max; y++)
                {
                    list.Add(new Vector2(x, y));
                }
            }
            return list;
        }

        /// <summary>
        /// Unit-cell grid with floor rows [floorFromY..floorToY] and wall rows [wallFromY..wallToY] across [minX..maxX]
        /// (cell centre = cell + 0.5), so the real placement service sees the same floor/wall seam as the Catacombs tilemaps.
        /// </summary>
        private sealed class WallOverFloorGrid : ICollapseSurfaceGrid
        {
            private readonly int _minX;
            private readonly int _maxX;
            private readonly int _floorFromY;
            private readonly int _floorToY;
            private readonly int _wallFromY;
            private readonly int _wallToY;

            public Vector2Int? BlockedOverlayCell;
            public Vector2Int? MissingFloorCell;

            public WallOverFloorGrid(int minX, int maxX, int floorFromY, int floorToY, int wallFromY, int wallToY)
            {
                _minX = minX;
                _maxX = maxX;
                _floorFromY = floorFromY;
                _floorToY = floorToY;
                _wallFromY = wallFromY;
                _wallToY = wallToY;
            }

            public BoundsInt CellBounds => new BoundsInt(_minX, _floorFromY, 0, _maxX - _minX + 1, _wallToY - _floorFromY + 1, 1);

            public bool HasFloorTile(Vector2Int cell) =>
                cell.x >= _minX && cell.x <= _maxX && cell.y >= _floorFromY && cell.y <= _floorToY &&
                !(MissingFloorCell.HasValue && MissingFloorCell.Value == cell);

            public bool HasWallTile(Vector2Int cell) =>
                cell.x >= _minX && cell.x <= _maxX && cell.y >= _wallFromY && cell.y <= _wallToY;

            public bool HasBlockingFloorOverlay(Vector2Int cell) => BlockedOverlayCell.HasValue && BlockedOverlayCell.Value == cell;

            public Vector2 CellToWorldCenter(Vector2Int cell) => new Vector2(cell.x + 0.5f, cell.y + 0.5f);

            public Vector2 CellToWorldBottomLeft(Vector2Int cell) => new Vector2(cell.x, cell.y);
        }

        /// <summary>Value snapshot of the (reused) selection list so repeated runs can be compared.</summary>
        private sealed class SelectionResult : List<CollapseRockfallSelection>
        {
            public SelectionResult(List<CollapseRockfallSelection> source) : base(source) { }

            public override bool Equals(object obj)
            {
                if (obj is not SelectionResult other || other.Count != Count)
                {
                    return false;
                }

                for (int i = 0; i < Count; i++)
                {
                    if (this[i].Source != other[i].Source || this[i].Position != other[i].Position)
                    {
                        return false;
                    }
                }

                return true;
            }

            public override int GetHashCode() => Count;
        }
    }
}
#endif
