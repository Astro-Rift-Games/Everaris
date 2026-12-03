#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Linq;
using NUnit.Framework;
using Tests.EditMode.Player.Presentation;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tests.EditMode.Audio
{
    /// <summary>
    /// The exhaustion breathing loop of <see cref="PlayerAudioPresenter"/>: a looping attached source driven by the
    /// observed exhaustion, silent and error-free while no clip is assigned. AudioSource.isPlaying is not asserted
    /// (it is false without an audio device); the presenter's own loop state and the source configuration are.
    /// </summary>
    public sealed class ExhaustionFeedbackAudioTests
    {
        private const string SourceName = "ExhaustedBreath";
        private const float ClipVolume = 0.6f;

        private GameObject _player;
        private GameObject _managerObject;
        private AudioManager _manager;
        private PlayerAudioConfig _config;
        private AudioClip _clip;
        private PlayerAudioPresenter _presenter;
        private FakePlayerPresentationState _state;

        [SetUp]
        public void SetUp()
        {
            _player = new GameObject("PlayerAudioHost");
            _presenter = _player.AddComponent<PlayerAudioPresenter>();
            // Awake does not run in EditMode: the manager can create sources but is not the published singleton.
            _managerObject = new GameObject("AudioManagerHost");
            _manager = _managerObject.AddComponent<AudioManager>();
            _clip = AudioClip.Create("breath", 4410, 1, 44100, false);
            _config = ScriptableObject.CreateInstance<PlayerAudioConfig>();
            _state = new FakePlayerPresentationState { IsAimReadable = true };
            SetConfig(_config);
            _presenter.BindPresentationState(_state);
            _presenter.BindAudioManager(_manager);
        }

        [TearDown]
        public void TearDown()
        {
            if (_player != null) Object.DestroyImmediate(_player);
            if (_managerObject != null) Object.DestroyImmediate(_managerObject);
            if (_config != null) Object.DestroyImmediate(_config);
            if (_clip != null) Object.DestroyImmediate(_clip);
        }

        private void SetConfig(PlayerAudioConfig config)
        {
            var serialized = new SerializedObject(_presenter);
            serialized.FindProperty("_audioConfig").objectReferenceValue = config;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private void AddBreathEntry(bool withClip = true, bool loop = true)
        {
            var serialized = new SerializedObject(_config);
            SerializedProperty entries = serialized.FindProperty("_entries");
            entries.arraySize++;
            SerializedProperty entry = entries.GetArrayElementAtIndex(entries.arraySize - 1);
            entry.FindPropertyRelative("Key").stringValue = AudioKeys.ExhaustedBreath;
            SerializedProperty clips = entry.FindPropertyRelative("Clip._clips");
            clips.arraySize = withClip ? 1 : 0;
            if (withClip) clips.GetArrayElementAtIndex(0).objectReferenceValue = _clip;
            entry.FindPropertyRelative("Clip._volume").floatValue = ClipVolume;
            entry.FindPropertyRelative("Clip._spatialBlend").floatValue = 1f;
            entry.FindPropertyRelative("Clip._loop").boolValue = loop;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private AudioSource[] Sources() => _player.GetComponentsInChildren<AudioSource>(true);

        private void Exhaust(bool value = true) => _state.IsExhausted = value;

        private void Step(int frames = 1)
        {
            for (int i = 0; i < frames; i++) _presenter.StepExhaustionLoop();
        }

        [Test]
        public void Key_IsTheCanonicalSpelling_AndAnOptionalPlayerKeySoItStaysSilentWithoutContent()
        {
            Assert.That(AudioKeys.ExhaustedBreath, Is.EqualTo("ExhaustedBreath"));
            AudioKeySpec player = AudioKeys.SpecFor(typeof(PlayerAudioConfig));
            Assert.That(player.Optional, Does.Contain(AudioKeys.ExhaustedBreath));
            Assert.That(player.Required, Does.Not.Contain(AudioKeys.ExhaustedBreath));
            Assert.That(player.FindMissing(new[] { AudioKeys.Step, AudioKeys.TakeDamage }), Is.Empty);
            Assert.That(player.FindUnknown(new[] { AudioKeys.ExhaustedBreath }), Is.Empty);
            Assert.That(AudioKeys.SpecFor(typeof(EnemyAudioConfig)).IsKnown(AudioKeys.ExhaustedBreath), Is.False,
                "only the player has an exhaustion tell");
        }

        [Test]
        public void Exhaustion_StartsALoopingAttachedSourceWithTheConfiguredClip()
        {
            AddBreathEntry();
            Exhaust();

            Step();

            Assert.That(_presenter.IsBreathLoopActive, Is.True);
            AudioSource source = Sources().Single(candidate => candidate.name == SourceName);
            Assert.That(source.transform.IsChildOf(_player.transform), Is.True, "attached: it follows the player");
            Assert.That(source.loop, Is.True, "CustomClip.Loop is respected");
            Assert.That(source.clip, Is.SameAs(_clip));
            Assert.That(source.spatialBlend, Is.EqualTo(1f), "heard by the other players, positioned in the world");
        }

        [Test]
        public void HoldingExhaustion_StartsTheLoopOnlyOnce()
        {
            AddBreathEntry();
            Exhaust();
            Step();
            AudioSource source = Sources().Single(candidate => candidate.name == SourceName);
            source.pitch = 2f; // a restart would reapply the configured pitch (1)

            Step(120);

            Assert.That(Sources().Count(candidate => candidate.name == SourceName), Is.EqualTo(1));
            Assert.That(source.pitch, Is.EqualTo(2f), "the loop was not restarted");
            Assert.That(_presenter.IsBreathLoopActive, Is.True);
        }

        [Test]
        public void AlreadyExhaustedOnFirstObservation_StartsTheLoopAsASteadyState()
        {
            AddBreathEntry();
            Exhaust();

            Step();

            Assert.That(_presenter.IsBreathLoopActive, Is.True, "a late joiner or a restored host hears the tell; it is a level, not a one-shot");
        }

        [Test]
        public void Recovery_StopsTheLoop_AndExhaustingAgainRestartsIt()
        {
            AddBreathEntry();
            Exhaust();
            Step();

            Exhaust(false);
            Step();
            Assert.That(_presenter.IsBreathLoopActive, Is.False);

            Exhaust();
            Step();
            Assert.That(_presenter.IsBreathLoopActive, Is.True);
            Assert.That(Sources().Count(candidate => candidate.name == SourceName), Is.EqualTo(1), "the source is reused");
        }

        [Test]
        public void Downed_Dead_AndUnreadable_StopTheLoopAtOnce()
        {
            AddBreathEntry();
            Exhaust();
            Step();

            _state.IsDowned = true;
            Step();
            Assert.That(_presenter.IsBreathLoopActive, Is.False, "downed");

            _state.IsDowned = false;
            Step();
            Assert.That(_presenter.IsBreathLoopActive, Is.True, "revived while still exhausted");

            _state.IsAlive = false;
            Step();
            Assert.That(_presenter.IsBreathLoopActive, Is.False, "dead");

            _state.IsAlive = true;
            Step();
            _state.IsAimReadable = false;
            Step();
            Assert.That(_presenter.IsBreathLoopActive, Is.False, "unreadable (despawn, restore)");
        }

        [Test]
        public void Release_StopsTheLoop_AndAReEnableWhileStillExhaustedRestartsIt()
        {
            AddBreathEntry();
            Exhaust();
            Step();

            _presenter.ReleaseBreathLoop();
            Assert.That(_presenter.IsBreathLoopActive, Is.False);

            Step();
            Assert.That(_presenter.IsBreathLoopActive, Is.True, "the observation resumes from the live state");
        }

        [Test]
        public void NeverExhausted_NeverCreatesASource()
        {
            AddBreathEntry();

            Step(60);

            Assert.That(Sources(), Is.Empty);
            Assert.That(_presenter.IsBreathLoopActive, Is.False);
        }

        [Test]
        public void NoEntryForTheKey_IsSilent_NoSourceNoLog()
        {
            Exhaust();

            Step(30);

            Assert.That(_presenter.IsBreathLoopActive, Is.False);
            Assert.That(Sources(), Is.Empty);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void EntryWithoutClips_TheShippedPlaceholder_IsSilent_NoSourceNoLog()
        {
            AddBreathEntry(withClip: false);
            Exhaust();

            Step(30);

            Assert.That(_presenter.IsBreathLoopActive, Is.False);
            Assert.That(Sources(), Is.Empty);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void ClipAssignedLater_StartsWhileStillExhausted()
        {
            AddBreathEntry(withClip: false);
            Exhaust();
            Step(5);
            Assert.That(_presenter.IsBreathLoopActive, Is.False);

            _config = ReplaceConfigWithClip();
            Step();

            Assert.That(_presenter.IsBreathLoopActive, Is.True);
        }

        [Test]
        public void WithoutAnAudioManager_StaysSilentWithoutErrors_AndStartsWhenOneAppears()
        {
            AddBreathEntry();
            _presenter.BindAudioManager(null);
            Exhaust();

            Step(10);
            Assert.That(_presenter.IsBreathLoopActive, Is.False);
            Assert.That(Sources(), Is.Empty);
            LogAssert.NoUnexpectedReceived();

            _presenter.BindAudioManager(_manager);
            Step();
            Assert.That(_presenter.IsBreathLoopActive, Is.True);
        }

        [Test]
        public void WithoutAConfig_StaysSilentWithoutErrors()
        {
            SetConfig(null);
            Exhaust();

            Step(10);

            Assert.That(_presenter.IsBreathLoopActive, Is.False);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void LoopVolume_FollowsTheElevationAttenuationOfTheListener()
        {
            AddBreathEntry();
            Exhaust();
            Step();
            AudioSource source = Sources().Single(candidate => candidate.name == SourceName);
            Assert.That(source.volume, Is.EqualTo(ClipVolume).Within(0.0001f), "same cota: full configured volume");

            _manager.SetListenerElevationContext(1, ElevationBand.Base);
            Step();

            Assert.That(source.volume, Is.LessThan(ClipVolume), "a listener on another floor hears it attenuated");
        }

        [Test]
        public void PlayerAudioConfigAsset_ShipsTheLoopingPlaceholderEntryWithoutAClip()
        {
            string[] guids = AssetDatabase.FindAssets("t:PlayerAudioConfig", new[] { "Assets/Scriptable Objects/Audio" });
            Assert.That(guids, Is.Not.Empty);
            var asset = AssetDatabase.LoadAssetAtPath<PlayerAudioConfig>(AssetDatabase.GUIDToAssetPath(guids[0]));
            SerializedProperty entries = new SerializedObject(asset).FindProperty("_entries");
            SerializedProperty entry = Enumerable.Range(0, entries.arraySize)
                .Select(entries.GetArrayElementAtIndex)
                .FirstOrDefault(candidate => candidate.FindPropertyRelative("Key").stringValue == AudioKeys.ExhaustedBreath);

            Assert.That(entry, Is.Not.Null, "an Inspector slot for the future clip");
            Assert.That(entry.FindPropertyRelative("Clip._loop").boolValue, Is.True);
            Assert.That(entry.FindPropertyRelative("Clip._spatialBlend").floatValue, Is.EqualTo(1f), "world sound, heard by every peer");
            Assert.That(entry.FindPropertyRelative("Clip._clips").arraySize, Is.EqualTo(0), "no clip until audio delivers it");
        }

        private PlayerAudioConfig ReplaceConfigWithClip()
        {
            // The config instance stays the same; its entry gets the clip, as a designer would in the Inspector.
            var serialized = new SerializedObject(_config);
            SerializedProperty clips = serialized.FindProperty("_entries").GetArrayElementAtIndex(0).FindPropertyRelative("Clip._clips");
            clips.arraySize = 1;
            clips.GetArrayElementAtIndex(0).objectReferenceValue = _clip;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            return _config;
        }
    }
}
#endif
