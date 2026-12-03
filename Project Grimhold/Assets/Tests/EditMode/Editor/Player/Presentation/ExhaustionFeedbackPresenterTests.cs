using System.Reflection;
using NUnit.Framework;
using Tests.EditMode.Player.Presentation;
using UnityEngine;
using UnityEngine.TestTools;

public sealed class ExhaustionFeedbackPresenterTests
{
    private const float Frame = 1f / 60f;

    private GameObject _root;
    private GameObject _overlay;
    private ParticleSystem _particles;
    private FakePlayerPresentationState _state;
    private ExhaustionFeedbackPresenter _presenter;

    [SetUp]
    public void SetUp()
    {
        _root = new GameObject("NetworkPlayerRoot");
        var visual = new GameObject("VisualRoot");
        visual.transform.SetParent(_root.transform, false);
        _overlay = new GameObject("ExhaustionBreath");
        _overlay.transform.SetParent(visual.transform, false);
        _particles = _overlay.AddComponent<ParticleSystem>();
        ParticleSystem.MainModule main = _particles.main;
        main.playOnAwake = false;
        main.loop = true;
        _overlay.SetActive(false);

        _state = new FakePlayerPresentationState { IsAimReadable = true };
        _presenter = _root.AddComponent<ExhaustionFeedbackPresenter>();
        SetField("_overlay", _overlay);
        SetField("_particles", _particles);
        SetField("_fadeOutSeconds", 0.3f);
        _presenter.BindPresentationState(_state);
    }

    [TearDown]
    public void TearDown()
    {
        if (_root != null) Object.DestroyImmediate(_root);
    }

    private void SetField(string name, object value)
    {
        FieldInfo field = typeof(ExhaustionFeedbackPresenter).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.That(field, Is.Not.Null, $"serialized field {name} must exist");
        field.SetValue(_presenter, value);
    }

    // EditMode runs no OnEnable/OnDisable for a plain MonoBehaviour, so the lifecycle is driven explicitly.
    private void Enable() => _presenter.InitializePresentation();

    private void Step(int frames = 1)
    {
        for (int i = 0; i < frames; i++) _presenter.Step(Frame);
    }

    [Test]
    public void Enable_KeepsTheOverlayHiddenUntilExhaustionIsObserved()
    {
        _overlay.SetActive(true);

        Enable();
        Step(3);

        Assert.That(_overlay.activeSelf, Is.False);
        Assert.That(_presenter.Phase, Is.EqualTo(ExhaustionFeedbackPhase.Hidden));
    }

    [Test]
    public void Exhaustion_ShowsTheOverlayAndStartsTheBreathPuffs()
    {
        Enable();
        Step();
        _state.IsExhausted = true;

        Step();

        Assert.That(_overlay.activeSelf, Is.True);
        Assert.That(_particles.isEmitting, Is.True);
        Assert.That(_presenter.Phase, Is.EqualTo(ExhaustionFeedbackPhase.Breathing));
    }

    [Test]
    public void AlreadyExhaustedOnFirstObservation_ShowsTheSteadyStateWithoutAOneShotBurst()
    {
        _state.IsExhausted = true;
        Enable();

        Step();

        Assert.That(_overlay.activeSelf, Is.True, "a late joiner or a restored host still sees the tell");
        Assert.That(_particles.particleCount, Is.EqualTo(0), "the overlay never emits a burst, it only runs the looping system");
    }

    [Test]
    public void Recovery_StopsNewPuffsAndFadesOutBeforeHiding()
    {
        _state.IsExhausted = true;
        Enable();
        Step();
        _state.IsExhausted = false;

        Step();

        Assert.That(_presenter.Phase, Is.EqualTo(ExhaustionFeedbackPhase.FadingOut));
        Assert.That(_overlay.activeSelf, Is.True, "the in-flight puffs fade out instead of popping");
        Assert.That(_particles.isEmitting, Is.False, "no new puff once the player has recovered");

        Step(10);
        Assert.That(_overlay.activeSelf, Is.True, "still inside the 0.3 s fade");

        Step(10);
        Assert.That(_overlay.activeSelf, Is.False);
        Assert.That(_presenter.Phase, Is.EqualTo(ExhaustionFeedbackPhase.Hidden));
    }

    [Test]
    public void ExhaustedAgainDuringTheFade_ResumesTheBreath()
    {
        _state.IsExhausted = true;
        Enable();
        Step();
        _state.IsExhausted = false;
        Step(3);

        _state.IsExhausted = true;
        Step();

        Assert.That(_presenter.Phase, Is.EqualTo(ExhaustionFeedbackPhase.Breathing));
        Assert.That(_particles.isEmitting, Is.True);
        Assert.That(_overlay.activeSelf, Is.True);
    }

    [Test]
    public void NeverExhausted_NeverShowsTheOverlay()
    {
        Enable();

        Step(120);

        Assert.That(_overlay.activeSelf, Is.False);
    }

    [Test]
    public void UnreadableFrame_HidesAtOnce_AndAReadableExhaustedFrameShowsTheSteadyStateAgain()
    {
        _state.IsExhausted = true;
        Enable();
        Step();
        _state.IsAimReadable = false;

        Step();

        Assert.That(_overlay.activeSelf, Is.False, "an unreadable object (despawn, restore) shows nothing");
        _state.IsAimReadable = true;
        Step();
        Assert.That(_overlay.activeSelf, Is.True);
        Assert.That(_particles.particleCount, Is.EqualTo(0), "no burst on the way back");
    }

    [Test]
    public void Downed_HidesAtOnceWithoutFading_AndRevivingWhileStillExhaustedShowsItAgain()
    {
        _state.IsExhausted = true;
        Enable();
        Step();

        _state.IsDowned = true;
        Step();

        Assert.That(_overlay.activeSelf, Is.False);
        Assert.That(_presenter.Phase, Is.EqualTo(ExhaustionFeedbackPhase.Hidden));
        _state.IsDowned = false;
        Step();
        Assert.That(_overlay.activeSelf, Is.True);
    }

    [Test]
    public void Dead_HidesAtOnce()
    {
        _state.IsExhausted = true;
        Enable();
        Step();

        _state.IsAlive = false;
        Step();

        Assert.That(_overlay.activeSelf, Is.False);
    }

    [Test]
    public void OverlayWithoutAParticleSystem_IsToggledAlone_SoASpriteAnimationCanReplaceThePlaceholder()
    {
        SetField("_particles", null);
        _state.IsExhausted = true;
        Enable();

        Step();
        Assert.That(_overlay.activeSelf, Is.True);

        _state.IsExhausted = false;
        Step(30);
        Assert.That(_overlay.activeSelf, Is.False);
    }

    [Test]
    public void Release_HidesTheOverlayAndForgetsTheObservation()
    {
        _state.IsExhausted = true;
        Enable();
        Step();

        _presenter.ReleasePresentation();

        Assert.That(_overlay.activeSelf, Is.False);
        Assert.That(_presenter.Phase, Is.EqualTo(ExhaustionFeedbackPhase.Hidden));
    }

    [Test]
    public void StepBeforeEnable_DoesNothing()
    {
        _state.IsExhausted = true;

        Step(5);

        Assert.That(_overlay.activeSelf, Is.False);
    }

    [Test]
    public void OverlayThatIsNotAChildOfThePresenter_FailsClearlyAndDisablesThePresenter()
    {
        SetField("_overlay", _root);
        LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("ExhaustionFeedbackPresenter requires"));

        Enable();

        Assert.That(_presenter.enabled, Is.False);
        Step(3);
        Assert.That(_root.activeSelf, Is.True, "the network root is never toggled");
    }
}
