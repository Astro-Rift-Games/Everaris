using NUnit.Framework;
using UnityEditor;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Assert = NUnit.Framework.Assert;

namespace Tests.EditMode.Art
{
    // Guards the Catacombs ambient post-processing profile: the pressure-driven Vignette stays available to
    // DungeonPressureAmbientPresenter, while Bloom, Split Toning and Film Grain add a subtle, readable atmosphere.
    public sealed class DungeonAmbientVolumeProfileTests
    {
        private const string ProfilePath = "Assets/Scriptable Objects/DungeonAmbientVolumeProfile.asset";
        private const float MinBloomThreshold = 1f;
        private const float MaxFilmGrainIntensity = 0.15f;

        private VolumeProfile _profile;

        [OneTimeSetUp]
        public void LoadProfile()
        {
            _profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(ProfilePath);
            Assert.IsNotNull(_profile, $"Missing volume profile at {ProfilePath}");
        }

        [Test]
        public void Vignette_StaysAvailableForThePressurePresenter()
        {
            // Only presence is pinned: the presenter owns Vignette.active at runtime and in Edit mode.
            Assert.IsTrue(_profile.TryGet(out Vignette _), "Vignette override was removed from the profile.");
        }

        [Test]
        public void Bloom_IsActiveAndOnlyCatchesBrightGlow()
        {
            Assert.IsTrue(_profile.TryGet(out Bloom bloom), "Bloom override is missing.");
            Assert.IsTrue(bloom.active);
            Assert.IsTrue(bloom.threshold.overrideState, "Bloom threshold must be overridden so flat sprites do not bloom.");
            Assert.GreaterOrEqual(bloom.threshold.value, MinBloomThreshold);
            Assert.IsTrue(bloom.intensity.overrideState);
            Assert.Greater(bloom.intensity.value, 0f);
        }

        [Test]
        public void SplitToning_IsActive()
        {
            Assert.IsTrue(_profile.TryGet(out SplitToning splitToning), "SplitToning override is missing.");
            Assert.IsTrue(splitToning.active);
            Assert.IsTrue(splitToning.shadows.overrideState);
            Assert.IsTrue(splitToning.highlights.overrideState);
        }

        [Test]
        public void FilmGrain_WhenPresent_StaysMinimal()
        {
            if (!_profile.TryGet(out FilmGrain grain))
            {
                Assert.Pass("Film grain is optional.");
            }

            Assert.LessOrEqual(grain.intensity.value, MaxFilmGrainIntensity);
        }
    }
}
