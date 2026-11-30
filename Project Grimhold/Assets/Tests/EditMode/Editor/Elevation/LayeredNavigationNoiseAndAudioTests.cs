using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Elevation
{
    public sealed class LayeredNavigationNoiseAndAudioTests
    {
        private ElevationConfig _config;

        [SetUp]
        public void SetUp()
        {
            _config = ElevationConfig.CreateRuntimeDefaults();
            NoisePerceptionRegistry.Active.Clear();
            LayeredNavigationGraph.Active = null;
        }

        [TearDown]
        public void TearDown()
        {
            NoisePerceptionRegistry.Active.Clear();
            LayeredNavigationGraph.Active = null;
            if (_config != null) Object.DestroyImmediate(_config);
        }

        [Test]
        public void CA01_CA09_LayeredAStar_RespectsCapabilities_DynamicLinks_OccupancyAndRupture()
        {
            var graph = new LayeredNavigationGraph(0, 8, 8, 1f, Vector2.zero);
            graph.FillBandWalkable(ElevationBand.Base, true);
            graph.FillBandWalkable(ElevationBand.Upper, true);

            var stairLink = new ElevationNavigationLink(
                linkId: 1,
                floorIndex: 0,
                lowerNode: new LayeredNodeCoord(0, ElevationBand.Base, 2, 2),
                upperNode: new LayeredNodeCoord(0, ElevationBand.Upper, 2, 3),
                connectionType: ElevationConnectionType.StructuralStair,
                isBidirectional: true);
            graph.AddOrUpdateLink(stairLink);

            var solver = new LayeredAStarSolver();
            var path = new List<LayeredNodeCoord>();
            var start = new LayeredNodeCoord(0, ElevationBand.Base, 0, 0);
            var goal = new LayeredNodeCoord(0, ElevationBand.Upper, 5, 5);

            // Standard terrestrial enemy (and Specter) can use structural stairs.
            Assert.That(EnemyVerticalCapabilities.SpecterStandard.CanChangeElevationFreely, Is.False);
            Assert.That(solver.TryFindPath(graph, in start, in goal, EnemyVerticalCapabilities.TerrestrialStandard, path), Is.True);
            Assert.That(path[path.Count - 1], Is.EqualTo(goal));

            // Incapable archetype (no stair ability) cannot reach upper cota.
            EnemyVerticalCapabilities noStairs = EnemyVerticalCapabilities.TerrestrialStandard;
            noStairs.CanUseStructuralStairs = false;
            Assert.That(solver.TryFindPath(graph, in start, in goal, in noStairs, path), Is.False);

            // Dynamic Rope link enables capable archetype, blocks while occupied, and floor rupture removes upper cells.
            graph.RegisterDynamicConnectionLink(2, 0, ElevationBand.Base, new Vector2(4f, 4f), ElevationBand.Upper, new Vector2(4f, 4f), ElevationConnectionType.Rope, false);
            EnemyVerticalCapabilities ropeClimber = noStairs;
            ropeClimber.CanUseRope = true;
            Assert.That(solver.TryFindPath(graph, in start, in goal, in ropeClimber, path), Is.True);

            graph.SetLinkOccupancy(2, true);
            Assert.That(solver.TryFindPath(graph, in start, in goal, in ropeClimber, path), Is.False);

            int versionBeforeRupture = graph.TopologyVersion;
            graph.NotifyFloorRuptured(0, ElevationBand.Upper, new Bounds(new Vector3(5f, 5f, 0f), new Vector3(1f, 1f, 1f)));
            Assert.That(graph.TopologyVersion, Is.GreaterThan(versionBeforeRupture));
            Assert.That(graph.IsWalkable(ElevationBand.Upper, 5, 5), Is.False);
        }

        [Test]
        public void CA09_StrandedEnemyAfterFall_EstablishesFallbackPatrolOnCurrentCota()
        {
            var graph = new LayeredNavigationGraph(0, 6, 6, 1f, Vector2.zero);
            graph.FillBandWalkable(ElevationBand.Base, true);
            graph.FillBandWalkable(ElevationBand.Upper, true);
            // No link back to Upper!

            var solver = new LayeredAStarSolver();
            var current = new SpatialIdentity(0, new Vector2(2f, 2f), ElevationBand.Base, 0f);
            var originalHome = new SpatialIdentity(0, new Vector2(2f, 2f), ElevationBand.Upper, 1f);

            bool usedFallback = EnemyVerticalPursuitRules.TryResolvePostFallHomeAnchor(
                graph, solver, EnemyVerticalCapabilities.TerrestrialStandard,
                in current, in originalHome, out SpatialIdentity resolvedHome);

            Assert.That(usedFallback, Is.True);
            Assert.That(resolvedHome.EffectiveBand, Is.EqualTo(ElevationBand.Base));
            Assert.That(resolvedHome.Position, Is.EqualTo(current.Position));
        }

        [Test]
        public void CA11_NoisePerception_MatchesDoc24Intensities_CrossCotaPropagationAndVolumeIndependence()
        {
            Assert.That(NoisePerceptionRules.ResolveDefaultIntensity(NoiseEventKind.Walk, _config), Is.EqualTo(20f));
            Assert.That(NoisePerceptionRules.ResolveDefaultIntensity(NoiseEventKind.Sprint, _config), Is.EqualTo(40f));
            Assert.That(NoisePerceptionRules.ResolveDefaultIntensity(NoiseEventKind.ConventionalCombat, _config), Is.EqualTo(60f));
            Assert.That(NoisePerceptionRules.ResolveDefaultIntensity(NoiseEventKind.HeavyImpact, _config), Is.EqualTo(80f));
            Assert.That(NoisePerceptionRules.ResolveDefaultIntensity(NoiseEventKind.FloorRupture, _config), Is.EqualTo(100f));

            var listenerOnBase = new SpatialIdentity(0, new Vector2(2f, 0f), ElevationBand.Base, 0f);
            var ruptureAbove = new NoiseEvent(0, ElevationBand.Upper, new Vector2(0f, 0f), 100f, NoiseEventKind.FloorRupture, 100);
            var walkAboveFar = new NoiseEvent(0, ElevationBand.Upper, new Vector2(8f, 0f), 20f, NoiseEventKind.Walk, 100);

            NoisePerceptionRegistry.Active.EmitNoise(in walkAboveFar);
            NoisePerceptionRegistry.Active.EmitNoise(in ruptureAbove);

            Assert.That(NoisePerceptionRegistry.Active.TryFindStrongestDetectableNoise(
                in listenerOnBase, currentTick: 105, maxAgeTicks: 30, listenerHearingThreshold: 5f,
                barrierCounter: null, out NoiseEvent strongest, out float perceived, _config), Is.True);
            Assert.That(strongest.Kind, Is.EqualTo(NoiseEventKind.FloorRupture));
            Assert.That(strongest.Position, Is.EqualTo(Vector2.zero));
            Assert.That(perceived, Is.GreaterThan(5f));
        }

        [Test]
        public void TASK360_ElevationAudioAttenuation_MatchesDoc24Section51Multipliers()
        {
            Assert.That(ElevationAudioAttenuationRules.ComputeAttenuatedVolume(
                1f, 0, ElevationBand.Base, 0, ElevationBand.Base, false, 0, _config), Is.EqualTo(1.00f).Within(0.001f));

            Assert.That(ElevationAudioAttenuationRules.ComputeAttenuatedVolume(
                1f, 0, ElevationBand.Base, 0, ElevationBand.Upper, hasOpenVerticalConnection: true, 0, _config), Is.EqualTo(0.80f).Within(0.001f));

            Assert.That(ElevationAudioAttenuationRules.ComputeAttenuatedVolume(
                1f, 0, ElevationBand.Base, 0, ElevationBand.Upper, hasOpenVerticalConnection: false, 0, _config), Is.EqualTo(0.50f).Within(0.001f));

            Assert.That(ElevationAudioAttenuationRules.ComputeAttenuatedVolume(
                1f, 0, ElevationBand.Lower, 0, ElevationBand.Upper, hasOpenVerticalConnection: false, 0, _config), Is.EqualTo(0.25f).Within(0.001f));
        }
    }
}
