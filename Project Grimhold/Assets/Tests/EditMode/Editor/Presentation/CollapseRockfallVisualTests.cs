#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// TASK-338 presentation: rockfall visuals mirror authoritative <see cref="CollapseRockfallNetState"/>
    /// (lazy pooled slots, warning marker growth, impact fade, sequence-based reuse) without colliders or gameplay writes.
    /// </summary>
    public sealed class CollapseRockfallVisualTests
    {
        private const float Radius = 1.25f;

        private GameObject _rootGo;
        private GameObject _presenterGo;
        private CollapseRiftConfig _config;
        private Texture2D _dummyTex;
        private Sprite _dummySprite;

        [SetUp]
        public void SetUp()
        {
            _dummyTex = new Texture2D(16, 16);
            _dummySprite = Sprite.Create(_dummyTex, new Rect(0, 0, 16, 16), new Vector2(0.5f, 0.5f), 16f);
            _config = ScriptableObject.CreateInstance<CollapseRiftConfig>();
            _config.ConfigureForTests(
                floorSpawn: Sprites(7), floorDormant: _dummySprite, floorTelegraph: Sprites(7), floorEruption: Sprites(7),
                floorCooldown: Sprites(8), wallSpawn: Sprites(7), wallStage1: Sprites(1), wallStage2: Sprites(7),
                wallStage3: Sprites(7), wallStage4: Sprites(8), stage2FloorCount: 1, stage3FloorCount: 1, wallCount: 1,
                wallFrameIntervalSeconds: 0.2f);
            _rootGo = new GameObject("RockfallPoolRoot");
        }

        [TearDown]
        public void TearDown()
        {
            if (_presenterGo != null) Object.DestroyImmediate(_presenterGo);
            if (_rootGo != null) Object.DestroyImmediate(_rootGo);
            if (_config != null) Object.DestroyImmediate(_config);
            if (_dummySprite != null) Object.DestroyImmediate(_dummySprite);
            if (_dummyTex != null) Object.DestroyImmediate(_dummyTex);
        }

        private Sprite[] Sprites(int count)
        {
            var arr = new Sprite[count];
            for (int i = 0; i < count; i++) arr[i] = _dummySprite;
            return arr;
        }

        private sealed class EmptyGrid : ICollapseSurfaceGrid
        {
            public BoundsInt CellBounds => new BoundsInt(0, 0, 0, 1, 1, 1);
            public bool HasFloorTile(Vector2Int cell) => false;
            public bool HasWallTile(Vector2Int cell) => false;
            public bool HasBlockingFloorOverlay(Vector2Int cell) => false;
            public Vector2 CellToWorldCenter(Vector2Int cell) => new Vector2(cell.x + 0.5f, cell.y + 0.5f);
            public Vector2 CellToWorldBottomLeft(Vector2Int cell) => new Vector2(cell.x, cell.y);
        }

        private static CollapseRockfallNetState State(
            CollapseRockfallStage stage, int sequence = 1, Vector2? position = null, int start = 100, int impact = 160, int end = 190) =>
            new CollapseRockfallNetState
            {
                Stage = stage,
                Sequence = sequence,
                Position = position ?? new Vector2(12f, -4f),
                StartTick = start,
                ImpactTick = impact,
                EndTick = end
            };

        [Test]
        public void Pool_CreatesVisualsLazily_OnlyForActiveSlots_AndReusesThem()
        {
            var pool = new CollapseRockfallVisualPool(_rootGo.transform, _config);

            pool.Apply(3, State(CollapseRockfallStage.Inactive), 100, Radius, false);
            Assert.That(pool.CreatedCount, Is.EqualTo(0), "Inactive slots never allocate a visual.");

            pool.Apply(3, State(CollapseRockfallStage.Warning), 100, Radius, false);
            Assert.That(pool.CreatedCount, Is.EqualTo(1));
            CollapseRockfallVisual first = pool.GetVisual(3);
            Assert.That(first, Is.Not.Null);

            pool.Apply(3, State(CollapseRockfallStage.Inactive), 200, Radius, false);
            pool.Apply(3, State(CollapseRockfallStage.Warning, sequence: 2), 300, Radius, false);
            Assert.That(pool.CreatedCount, Is.EqualTo(1), "A reused slot keeps its visual.");
            Assert.That(pool.GetVisual(3), Is.SameAs(first));
        }

        [Test]
        public void Warning_ShowsLegibleMarkerAtPositionWithAreaDiameter_GrowingWithTicks()
        {
            var pool = new CollapseRockfallVisualPool(_rootGo.transform, _config);
            var position = new Vector2(12f, -4f);

            pool.Apply(0, State(CollapseRockfallStage.Warning, position: position), 100, Radius, false);
            CollapseRockfallVisual visual = pool.GetVisual(0);
            float earlyFill = visual.FillRenderer.transform.localScale.x;

            Assert.That(visual.IsShown, Is.True);
            Assert.That((Vector2)visual.transform.position, Is.EqualTo(position));
            Assert.That(visual.RingRenderer.enabled, Is.True);
            Assert.That(visual.RingRenderer.transform.localScale.x, Is.EqualTo(2f * Radius).Within(1e-4f));
            Assert.That(visual.FillRenderer.enabled, Is.True);

            pool.Apply(0, State(CollapseRockfallStage.Warning, position: position), 159, Radius, false);
            float lateFill = visual.FillRenderer.transform.localScale.x;

            Assert.That(lateFill, Is.GreaterThan(earlyFill), "The fill grows toward the full damage area.");
            Assert.That(lateFill, Is.LessThanOrEqualTo(2f * Radius + 1e-4f));
            Assert.That(visual.FillRenderer.color.a, Is.GreaterThan(0f));
        }

        [Test]
        public void Warning_ProgressIsDerivedFromTicks_SoAMidWarningFirstSightShowsMidProgress()
        {
            var pool = new CollapseRockfallVisualPool(_rootGo.transform, _config);

            pool.Apply(0, State(CollapseRockfallStage.Warning), 130, Radius, true);

            float expected = CollapseRockfallPresentationRules.MarkerDiameter(Radius) *
                CollapseRockfallPresentationRules.WarningFillScale(0.5f);
            Assert.That(pool.GetVisual(0).FillRenderer.transform.localScale.x, Is.EqualTo(expected).Within(1e-4f));
        }

        [Test]
        public void Impact_FadesOverTheLinger_AndSignalsALiveImpactOnlyOnce()
        {
            var pool = new CollapseRockfallVisualPool(_rootGo.transform, _config);
            pool.Apply(0, State(CollapseRockfallStage.Warning), 159, Radius, false);

            bool enteredLive = pool.Apply(0, State(CollapseRockfallStage.Impact), 160, Radius, false);
            CollapseRockfallVisual visual = pool.GetVisual(0);
            float alphaAtImpact = visual.FillRenderer.color.a;

            bool enteredAgain = pool.Apply(0, State(CollapseRockfallStage.Impact), 180, Radius, false);
            float alphaLater = visual.FillRenderer.color.a;

            Assert.That(enteredLive, Is.True);
            Assert.That(enteredAgain, Is.False);
            Assert.That(visual.IsShown, Is.True);
            Assert.That(visual.RingRenderer.enabled, Is.False, "The warning outline is dropped on impact.");
            Assert.That(alphaLater, Is.LessThan(alphaAtImpact));
        }

        [Test]
        public void Impact_FirstSeenWhileSuppressed_FromALateJoin_DoesNotSignalAnImpactBurst()
        {
            var pool = new CollapseRockfallVisualPool(_rootGo.transform, _config);

            bool signalled = pool.Apply(0, State(CollapseRockfallStage.Impact), 170, Radius, true);

            Assert.That(signalled, Is.False);
            Assert.That(pool.GetVisual(0).IsShown, Is.True, "A late joiner still sees the remaining impact fade.");
        }

        [Test]
        public void Inactive_HidesTheVisual_AndNewSequenceInReusedSlotRestartsTheWarning()
        {
            var pool = new CollapseRockfallVisualPool(_rootGo.transform, _config);
            pool.Apply(0, State(CollapseRockfallStage.Warning, sequence: 1), 159, Radius, false);
            pool.Apply(0, State(CollapseRockfallStage.Impact, sequence: 1), 170, Radius, false);
            CollapseRockfallVisual visual = pool.GetVisual(0);

            pool.Apply(0, State(CollapseRockfallStage.Inactive, sequence: 1), 195, Radius, false);
            Assert.That(visual.IsShown, Is.False);
            Assert.That(visual.FillRenderer.enabled, Is.False);
            Assert.That(visual.RingRenderer.enabled, Is.False);

            var next = State(CollapseRockfallStage.Warning, sequence: 2, position: new Vector2(30f, 5f), start: 300, impact: 360, end: 390);
            bool enteredImpact = pool.Apply(0, next, 300, Radius, false);

            Assert.That(enteredImpact, Is.False);
            Assert.That(visual.IsShown, Is.True);
            Assert.That(visual.RingRenderer.enabled, Is.True);
            Assert.That((Vector2)visual.transform.position, Is.EqualTo(new Vector2(30f, 5f)));
            Assert.That(visual.FillRenderer.transform.localScale.x,
                Is.EqualTo(CollapseRockfallPresentationRules.MarkerDiameter(Radius) * CollapseRockfallPresentationRules.WarningFillScale(0f)).Within(1e-4f));
        }

        [Test]
        public void Visuals_UseExistingFloorSorting_NeverAddColliders_AndHideAllClearsEverything()
        {
            var pool = new CollapseRockfallVisualPool(_rootGo.transform, _config);
            pool.Apply(0, State(CollapseRockfallStage.Warning, sequence: 1), 100, Radius, false);
            pool.Apply(1, State(CollapseRockfallStage.Warning, sequence: 2, position: new Vector2(3f, 3f)), 100, Radius, false);

            Assert.That(_rootGo.GetComponentsInChildren<Collider2D>(true), Is.Empty);
            Assert.That(_rootGo.GetComponentsInChildren<Collider>(true), Is.Empty);
            CollapseRockfallVisual visual = pool.GetVisual(0);
            Assert.That(visual.FillRenderer.sortingLayerName, Is.EqualTo("Floor"));
            Assert.That(visual.FillRenderer.sortingOrder, Is.GreaterThan(_config.FloorSortingOrder));

            pool.HideAll();
            Assert.That(pool.GetVisual(0).IsShown, Is.False);
            Assert.That(pool.GetVisual(1).IsShown, Is.False);
        }

        [Test]
        public void Dispose_DestroysEveryCreatedVisual()
        {
            var pool = new CollapseRockfallVisualPool(_rootGo.transform, _config);
            pool.Apply(0, State(CollapseRockfallStage.Warning), 100, Radius, false);
            Assert.That(_rootGo.transform.childCount, Is.EqualTo(1));

            pool.Dispose();

            Assert.That(pool.CreatedCount, Is.EqualTo(0));
            Assert.That(_rootGo.transform.childCount, Is.EqualTo(0));
        }

        [Test]
        public void Presenter_CreatesAndHidesRockfallVisualsFromFedStates_AndCleansUpOnReset()
        {
            _presenterGo = new GameObject("TestCollapseRiftPresenter");
            var presenter = _presenterGo.AddComponent<CollapseRiftPresenter>();
            presenter.Configure(null, _config, new EmptyGrid(), null, fallbackSeed: 7);

            presenter.ApplyRockfallState(2, State(CollapseRockfallStage.Warning, sequence: 4), 100, Radius, true);
            Assert.That(presenter.RockfallVisuals, Is.Not.Null);
            Assert.That(presenter.RockfallVisuals.CreatedCount, Is.EqualTo(1));
            Assert.That(presenter.RockfallVisuals.GetVisual(2).IsShown, Is.True);
            Assert.That(_presenterGo.GetComponentsInChildren<Collider2D>(true), Is.Empty);

            presenter.ApplyRockfallState(2, State(CollapseRockfallStage.Inactive, sequence: 4), 200, Radius, false);
            Assert.That(presenter.RockfallVisuals.GetVisual(2).IsShown, Is.False);

            presenter.ResetPresentation();
            Assert.That(presenter.RockfallVisuals, Is.Null);
            Assert.That(_presenterGo.transform.Find("CollapseRockfallsRoot"), Is.Null);
        }
    }
}
#endif
