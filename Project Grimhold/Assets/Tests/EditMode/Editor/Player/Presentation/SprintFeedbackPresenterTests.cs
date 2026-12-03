using System.Reflection;
using NUnit.Framework;
using Tests.EditMode.Player.Presentation;
using UnityEngine;
using UnityEngine.TestTools;

public sealed class SprintFeedbackPresenterTests
{
    private const float Frame = 1f / 60f;
    private const float Tolerance = 0.0001f;

    private GameObject _root;
    private Transform _visualRoot;
    private ParticleSystem _dust;
    private FakePlayerPresentationState _state;
    private SprintFeedbackPresenter _presenter;
    private Vector2 _position;

    [SetUp]
    public void SetUp()
    {
        _root = new GameObject("NetworkPlayerRoot");
        _visualRoot = new GameObject("VisualRoot").transform;
        _visualRoot.SetParent(_root.transform, false);
        var dustObject = new GameObject("SprintDust");
        dustObject.transform.SetParent(_root.transform, false);
        _dust = dustObject.AddComponent<ParticleSystem>();
        ParticleSystem.MainModule main = _dust.main;
        main.playOnAwake = false;
        main.loop = false;
        main.maxParticles = 64;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        ParticleSystem.EmissionModule emission = _dust.emission;
        emission.enabled = false;

        _state = new FakePlayerPresentationState { IsAimReadable = true };
        _presenter = _root.AddComponent<SprintFeedbackPresenter>();
        SetField("_visualRoot", _visualRoot);
        SetField("_dust", _dust);
        _presenter.BindPresentationState(_state);
    }

    [TearDown]
    public void TearDown()
    {
        if (_root != null)
        {
            Object.DestroyImmediate(_root);
        }
    }

    private void SetField(string name, object value)
    {
        FieldInfo field = typeof(SprintFeedbackPresenter).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.That(field, Is.Not.Null, $"serialized field {name} must exist");
        field.SetValue(_presenter, value);
    }

    // EditMode runs no OnEnable/OnDisable for a plain MonoBehaviour, so the lifecycle is driven explicitly.
    private void Enable() => _presenter.InitializePresentation();

    private void StepMoving(bool sprinting, Vector2 direction, int frames = 1)
    {
        _state.IsSprinting = sprinting;
        for (int i = 0; i < frames; i++)
        {
            _position += direction * 0.1f;
            _presenter.Step(Frame, _position);
        }
    }

    private void StepStill(bool sprinting, int frames = 1) => StepMoving(sprinting, Vector2.zero, frames);

    private static float Roll(Transform transform) => Mathf.DeltaAngle(0f, transform.localEulerAngles.z);

    [Test]
    public void FirstObservationWhileAlreadySprinting_EmitsNothingAndKeepsTheRestPose()
    {
        Enable();

        StepMoving(true, Vector2.right);

        Assert.That(_dust.particleCount, Is.EqualTo(0));
        Assert.That(_visualRoot.localScale, Is.EqualTo(Vector3.one));
    }

    [Test]
    public void SprintStart_EmitsTheDustBurstOnceAndSquashesTheVisualRoot()
    {
        Enable();
        StepMoving(false, Vector2.right);

        StepMoving(true, Vector2.right);

        Assert.That(_dust.particleCount, Is.EqualTo(4));
        Assert.That(_visualRoot.localScale.y, Is.LessThan(1f));
        Assert.That(_visualRoot.localScale.x, Is.GreaterThan(1f));
        Assert.That(_visualRoot.localScale.y, Is.EqualTo(0.92f).Within(Tolerance));
    }

    [Test]
    public void SprintStart_SquashRecoversToTheRestScaleWithinItsDuration()
    {
        Enable();
        StepMoving(false, Vector2.right);
        StepMoving(true, Vector2.right);
        Assert.That(_visualRoot.localScale.y, Is.LessThan(1f), "the squash is present right after the start");

        StepMoving(true, Vector2.right, frames: 10);

        Assert.That(_visualRoot.localScale.x, Is.EqualTo(1f).Within(Tolerance));
        Assert.That(_visualRoot.localScale.y, Is.EqualTo(1f).Within(Tolerance));
    }

    [Test]
    public void HoldingSprint_NeverReEmitsDust()
    {
        Enable();
        StepMoving(false, Vector2.right);
        StepMoving(true, Vector2.right);

        StepMoving(true, Vector2.right, frames: 120);

        Assert.That(_dust.particleCount, Is.EqualTo(4));
    }

    [Test]
    public void SprintStop_PlaysASmallerSettleAndEmitsNoDust()
    {
        Enable();
        StepMoving(false, Vector2.right);
        StepMoving(true, Vector2.right, frames: 30);
        int dustBefore = _dust.particleCount;

        StepMoving(false, Vector2.right);

        Assert.That(_dust.particleCount, Is.EqualTo(dustBefore));
        Assert.That(_visualRoot.localScale.y, Is.LessThan(1f));
        Assert.That(_visualRoot.localScale.y, Is.GreaterThan(0.92f), "the stop settle is subtler than the start squash");
        StepMoving(false, Vector2.right, frames: 10);
        Assert.That(_visualRoot.localScale.y, Is.EqualTo(1f).Within(Tolerance));
    }

    [Test]
    public void SprintRestartInsideTheMinimumInterval_SquashesAgainButDoesNotEmitMoreDust()
    {
        Enable();
        StepMoving(false, Vector2.right);
        StepMoving(true, Vector2.right);
        StepMoving(false, Vector2.right, frames: 5);

        StepMoving(true, Vector2.right);

        Assert.That(_dust.particleCount, Is.EqualTo(4));
        Assert.That(_visualRoot.localScale.y, Is.LessThan(1f));
    }

    [Test]
    public void SprintRestartAfterTheMinimumInterval_EmitsAnotherBurst()
    {
        Enable();
        StepMoving(false, Vector2.right);
        StepMoving(true, Vector2.right);
        StepMoving(false, Vector2.right, frames: 40);

        StepMoving(true, Vector2.right);

        Assert.That(_dust.particleCount, Is.EqualTo(8));
    }

    [Test]
    public void DustSystemThatFinishedAndStopped_StillEmitsOnTheNextBurst()
    {
        Enable();
        StepMoving(false, Vector2.right);
        StepMoving(true, Vector2.right);
        StepMoving(false, Vector2.right, frames: 40);
        _dust.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        Assert.That(_dust.isPlaying, Is.False);

        StepMoving(true, Vector2.right);

        Assert.That(_dust.particleCount, Is.EqualTo(4), "Emit with parameters only spawns while the system is playing");
    }

    [Test]
    public void ObjectNotReadable_DoesNotObserveSprint_AndTheNextReadableReadIsOnlyABaseline()
    {
        Enable();
        _state.IsAimReadable = false;
        StepMoving(true, Vector2.right, frames: 3);

        _state.IsAimReadable = true;
        StepMoving(true, Vector2.right);

        Assert.That(_dust.particleCount, Is.EqualTo(0));
        Assert.That(_visualRoot.localScale, Is.EqualTo(Vector3.one));
    }

    [Test]
    public void DustIsPushedBackwardsAgainstTheObservedMovementDirection()
    {
        Enable();
        StepMoving(false, Vector2.right, frames: 3);

        StepMoving(true, Vector2.right);

        var particles = new ParticleSystem.Particle[8];
        int count = _dust.GetParticles(particles);
        Assert.That(count, Is.EqualTo(4));
        for (int i = 0; i < count; i++)
        {
            Assert.That(particles[i].velocity.x, Is.LessThan(0f), $"particle {i} drifts behind a player running right");
        }
    }

    [Test]
    public void TickSteppedPosition_AtHighFrameRate_StillPushesDustBackAndLeansIntoTheMovement()
    {
        Enable();
        const float fps = 360f;
        const float deltaTime = 1f / fps;
        float time = 0f;

        // Sprint speed 6 u/s, render position only changes on 64 Hz ticks.
        void Advance(bool sprinting, float seconds)
        {
            _state.IsSprinting = sprinting;
            int frames = Mathf.RoundToInt(seconds * fps);
            for (int frame = 0; frame < frames; frame++)
            {
                time += deltaTime;
                _position = new Vector2(6f * Mathf.Floor(time * 64f + 1e-4f) / 64f, 0f);
                _presenter.Step(deltaTime, _position);
            }
        }

        Advance(sprinting: false, seconds: 0.5f);
        Advance(sprinting: true, seconds: 0.02f);

        var particles = new ParticleSystem.Particle[8];
        int count = _dust.GetParticles(particles);
        Assert.That(count, Is.EqualTo(4), "the sprint start puffed dust");
        for (int i = 0; i < count; i++)
        {
            Assert.That(particles[i].velocity.x, Is.LessThan(0f), $"particle {i} drifts behind a player running right");
        }

        Advance(sprinting: true, seconds: 1f);
        Assert.That(Roll(_visualRoot), Is.EqualTo(-3f).Within(0.1f), "the lean follows the observed direction");
    }

    [Test]
    public void SprintingRight_LeansTowardTheMovementAndReturnsUprightWhenItStops()
    {
        Enable();
        StepMoving(false, Vector2.right);

        StepMoving(true, Vector2.right, frames: 60);
        Assert.That(Roll(_visualRoot), Is.EqualTo(-3f).Within(0.1f));

        StepStill(false, frames: 90);
        Assert.That(Roll(_visualRoot), Is.EqualTo(0f).Within(0.05f));
    }

    [Test]
    public void SprintingLeft_LeansTheOtherWay_AndVerticalSprintStaysUpright()
    {
        Enable();
        StepMoving(false, Vector2.left);
        StepMoving(true, Vector2.left, frames: 60);
        Assert.That(Roll(_visualRoot), Is.EqualTo(3f).Within(0.1f));

        StepMoving(true, Vector2.up, frames: 90);
        Assert.That(Roll(_visualRoot), Is.EqualTo(0f).Within(0.1f));
    }

    [Test]
    public void WalkingNeverLeans()
    {
        Enable();

        StepMoving(false, Vector2.right, frames: 60);

        Assert.That(Roll(_visualRoot), Is.EqualTo(0f).Within(Tolerance));
    }

    [Test]
    public void ZeroAmplitudes_DisableEveryEffect()
    {
        SetField("_dustBurstCount", 0);
        SetField("_startSquashAmount", 0f);
        SetField("_stopSettleAmount", 0f);
        SetField("_leanDegrees", 0f);
        Enable();

        StepMoving(false, Vector2.right);
        StepMoving(true, Vector2.right, frames: 30);
        StepMoving(false, Vector2.right);

        Assert.That(_dust.particleCount, Is.EqualTo(0));
        Assert.That(_visualRoot.localScale, Is.EqualTo(Vector3.one));
        Assert.That(_visualRoot.localRotation, Is.EqualTo(Quaternion.identity));
    }

    [Test]
    public void Effects_ComposeWithTheBaseScaleAndNeverTouchTheNetworkRoot()
    {
        _visualRoot.localScale = new Vector3(2f, 2f, 1f);
        Enable();
        StepMoving(false, Vector2.right);

        StepMoving(true, Vector2.right);

        Assert.That(_visualRoot.localScale.x, Is.EqualTo(2f * 1.06f).Within(Tolerance));
        Assert.That(_visualRoot.localScale.y, Is.EqualTo(2f * 0.92f).Within(Tolerance));
        Assert.That(_root.transform.localScale, Is.EqualTo(Vector3.one));
        Assert.That(_root.transform.localRotation, Is.EqualTo(Quaternion.identity));
    }

    [Test]
    public void Disable_RestoresTheVisualRootRestPose()
    {
        Enable();
        StepMoving(false, Vector2.right);
        StepMoving(true, Vector2.right, frames: 3);

        _presenter.ReleasePresentation();

        Assert.That(_visualRoot.localScale, Is.EqualTo(Vector3.one));
        Assert.That(_visualRoot.localRotation, Is.EqualTo(Quaternion.identity));
    }

    [Test]
    public void IdlePresenter_NeverOverwritesPoseWrittenByOtherSystems()
    {
        Enable();
        StepMoving(false, Vector2.right);
        var landingSquash = new Vector3(1.16f, 0.82f, 1f);
        var otherRotation = Quaternion.Euler(0f, 0f, 20f);
        _visualRoot.localScale = landingSquash;
        _visualRoot.localRotation = otherRotation;

        StepMoving(false, Vector2.right, frames: 30);

        Assert.That(_visualRoot.localScale, Is.EqualTo(landingSquash));
        Assert.That(Quaternion.Angle(_visualRoot.localRotation, otherRotation), Is.LessThan(0.001f));
    }

    [Test]
    public void FailedInitialization_DoesNotWriteAnyPoseOnDisable()
    {
        _visualRoot.localScale = new Vector3(3f, 3f, 1f);
        SetField("_dust", null);
        LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("SprintFeedbackPresenter"));
        Enable();

        _presenter.ReleasePresentation();

        Assert.That(_visualRoot.localScale, Is.EqualTo(new Vector3(3f, 3f, 1f)));
    }

    [Test]
    public void VisualRootThatIsTheNetworkRoot_LogsAClearErrorAndDisablesThePresenter()
    {
        SetField("_visualRoot", _root.transform);
        LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("SprintFeedbackPresenter"));

        Enable();

        Assert.That(_presenter.enabled, Is.False);
        Assert.That(_root.transform.localScale, Is.EqualTo(Vector3.one));
    }

    [Test]
    public void MissingRig_LogsAClearErrorAndDisablesThePresenter()
    {
        SetField("_dust", null);
        LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("SprintFeedbackPresenter"));

        Enable();

        Assert.That(_presenter.enabled, Is.False);
    }
}
