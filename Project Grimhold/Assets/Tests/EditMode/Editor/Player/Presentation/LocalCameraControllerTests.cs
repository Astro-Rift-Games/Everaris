using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;

public sealed class LocalCameraControllerTests
{
    private const float Tolerance = 0.0001f;
    private const float Aspect = 16f / 9f;

    private GameObject _cameraObject;
    private Camera _camera;
    private CameraShakeController _shake;
    private CameraShakeConfig _shakeConfig;
    private LocalCameraController _controller;
    private GameplayCameraConfig _config;
    private GameObject _localPlayer;
    private GameObject _teammate;
    private FakeCursorSource _cursor;
    private GameObject _boundsObject;
    private GameplayCameraPreferencesTestScope _preferences;

    [SetUp]
    public void SetUp()
    {
        _preferences = new GameplayCameraPreferencesTestScope();
        _cameraObject = new GameObject("GameplayCameraUnderTest");
        _camera = _cameraObject.AddComponent<Camera>();
        _camera.orthographic = true;
        _camera.aspect = Aspect;
        _shake = _cameraObject.AddComponent<CameraShakeController>();
        _shakeConfig = ScriptableObject.CreateInstance<CameraShakeConfig>();
        _shake.Configure(_shakeConfig);
        _controller = _cameraObject.AddComponent<LocalCameraController>();

        _config = ScriptableObject.CreateInstance<GameplayCameraConfig>();
        EditConfig(maxOffsetDistance: 4f, followSpeed: 1000f, smoothTime: 0f, orthographicSize: 9f, safeMargin: 0.2f);

        var controllerObject = new SerializedObject(_controller);
        controllerObject.FindProperty("_config").objectReferenceValue = _config;
        controllerObject.ApplyModifiedPropertiesWithoutUndo();
        InvokeLifecycle("Awake");

        _localPlayer = new GameObject("LocalPlayer");
        _localPlayer.transform.position = new Vector3(10f, 5f, 0f);
        _teammate = new GameObject("Teammate");
        _teammate.transform.position = new Vector3(-20f, 30f, 0f);
        _cursor = new FakeCursorSource();
        _controller.SetCursorSource(_cursor);
    }

    [TearDown]
    public void TearDown()
    {
        Object.DestroyImmediate(_cameraObject);
        if (_boundsObject != null)
        {
            Object.DestroyImmediate(_boundsObject);
        }
        Object.DestroyImmediate(_localPlayer);
        Object.DestroyImmediate(_teammate);
        Object.DestroyImmediate(_config);
        Object.DestroyImmediate(_shakeConfig);
        _preferences.Dispose();
    }

    [Test]
    public void SetTarget_SnapsToTargetAtConfiguredDepth()
    {
        _controller.SetTarget(_localPlayer.transform, followCursor: true);

        AssertCameraAt(new Vector2(10f, 5f));
        Assert.That(_cameraObject.transform.position.z, Is.EqualTo(-10f).Within(Tolerance));
    }

    [Test]
    public void UpdateCamera_AppliesConfiguredOrthographicSize()
    {
        _controller.UpdateCamera(0.016f);

        Assert.That(_camera.orthographicSize, Is.EqualTo(9f).Within(Tolerance));
    }

    [Test]
    public void UpdateCamera_WithActivePixelPerfectCamera_DoesNotOverwriteCameraOrthographicSize()
    {
        _cameraObject.AddComponent<PixelPerfectCamera>();
        _camera.orthographicSize = 11.25f;
        InvokeLifecycle("Awake");
        EditConfigField("_orthographicSize", 9f);

        _controller.UpdateCamera(0.016f);

        Assert.That(_camera.orthographicSize, Is.EqualTo(11.25f).Within(Tolerance));
    }

    [Test]
    public void SetDebugOrthographicSizeOverride_WithPixelPerfectCamera_DisablesWhileActiveAndRestoresOnClear()
    {
        PixelPerfectCamera pp = _cameraObject.AddComponent<PixelPerfectCamera>();
        InvokeLifecycle("Awake");

        _controller.SetDebugOrthographicSizeOverride(7.5f);
        _controller.UpdateCamera(0.016f);

        Assert.That(pp.enabled, Is.False);
        Assert.That(_camera.orthographicSize, Is.EqualTo(7.5f).Within(Tolerance));

        _controller.SetDebugOrthographicSizeOverride(null);
        _controller.UpdateCamera(0.016f);

        Assert.That(pp.enabled, Is.True);
    }

    [Test]
    public void UpdateCamera_CursorTowardRightEdge_OffsetsTowardCursorUpToMaxDistance()
    {
        _controller.SetTarget(_localPlayer.transform, followCursor: true);
        _cursor.Viewport = new Vector2(1f, 0.5f);

        _controller.UpdateCamera(1f);

        AssertCameraAt(new Vector2(14f, 5f));
    }

    [Test]
    public void UpdateCamera_CursorHalfwayBetweenDeadZoneAndEdge_OffsetsHalfOfMaxDistance()
    {
        EditConfigField("_cursorDeadZone", 0.2f);
        _controller.SetTarget(_localPlayer.transform, followCursor: true);
        _cursor.Viewport = new Vector2(0.8f, 0.5f);

        _controller.UpdateCamera(1f);

        AssertCameraAt(new Vector2(12f, 5f));
    }

    [Test]
    public void UpdateCamera_CursorInsideConfiguredDeadZone_DoesNotOffset()
    {
        EditConfigField("_cursorDeadZone", 0.3f);
        _controller.SetTarget(_localPlayer.transform, followCursor: true);
        _cursor.Viewport = new Vector2(0.6f, 0.55f);

        _controller.UpdateCamera(1f);

        AssertCameraAt(new Vector2(10f, 5f));
    }

    [Test]
    public void UpdateCamera_CursorUnavailable_OffsetReturnsToZero()
    {
        _controller.SetTarget(_localPlayer.transform, followCursor: true);
        _cursor.Viewport = new Vector2(1f, 0.5f);
        _controller.UpdateCamera(1f);

        _cursor.Available = false;
        _controller.UpdateCamera(1f);

        AssertCameraAt(new Vector2(10f, 5f));
    }

    [Test]
    public void UpdateCamera_ConfigEditedAtRuntime_AppliesOnNextUpdate()
    {
        _controller.SetTarget(_localPlayer.transform, followCursor: true);
        _cursor.Viewport = new Vector2(1f, 0.5f);
        _controller.UpdateCamera(1f);

        EditConfig(maxOffsetDistance: 2f, followSpeed: 1000f, smoothTime: 0f, orthographicSize: 12f, safeMargin: 0.2f);
        _controller.UpdateCamera(1f);

        Assert.That(_camera.orthographicSize, Is.EqualTo(12f).Within(Tolerance));
        AssertCameraAt(new Vector2(12f, 5f));
    }

    [Test]
    public void UpdateCamera_PlayerPreferenceChangedAtRuntime_AppliesOnNextUpdate()
    {
        _controller.SetTarget(_localPlayer.transform, followCursor: true);
        _cursor.Viewport = new Vector2(1f, 0.5f);
        _controller.UpdateCamera(1f);
        AssertCameraAt(new Vector2(14f, 5f));

        GameplayCameraPreferences.Set(GameplayCameraPreferences.Setting.MaxOffsetDistance, 2f, _config);
        _controller.UpdateCamera(1f);

        AssertCameraAt(new Vector2(12f, 5f));
    }

    [Test]
    public void UpdateCamera_OrthographicSize_IgnoresPlayerPreferencesAndFollowsTheAssetLive()
    {
        // A stale or hand-edited key must never act as a zoom override.
        const string staleZoomKey = "Grimhold.Presentation.Camera.OrthographicSize";
        PlayerPrefs.SetFloat(staleZoomKey, 12f);
        try
        {
            GameplayCameraPreferences.Set(GameplayCameraPreferences.Setting.MaxOffsetDistance, 1f, _config);
            GameplayCameraPreferences.Set(GameplayCameraPreferences.Setting.SmoothTime, 0.5f, _config);
            GameplayCameraPreferences.Set(GameplayCameraPreferences.Setting.FollowSpeed, 5f, _config);

            _controller.UpdateCamera(0.016f);
            Assert.That(_camera.orthographicSize, Is.EqualTo(9f).Within(Tolerance));

            EditConfig(maxOffsetDistance: 4f, followSpeed: 1000f, smoothTime: 0f, orthographicSize: 11f, safeMargin: 0.2f);
            _controller.UpdateCamera(0.016f);
            Assert.That(_camera.orthographicSize, Is.EqualTo(11f).Within(Tolerance));
        }
        finally
        {
            PlayerPrefs.DeleteKey(staleZoomKey);
        }
    }

    [Test]
    public void UpdateCamera_NoPreferenceSet_AssetEditsApplyLiveToOffsetSmoothingAndFollowSpeed()
    {
        _controller.SetTarget(_localPlayer.transform, followCursor: true);
        _cursor.Viewport = new Vector2(1f, 0.5f);
        _controller.UpdateCamera(1f);
        AssertCameraAt(new Vector2(14f, 5f));

        EditConfig(maxOffsetDistance: 1.5f, followSpeed: 1000f, smoothTime: 0f, orthographicSize: 9f, safeMargin: 0.2f);
        _controller.UpdateCamera(1f);
        AssertCameraAt(new Vector2(11.5f, 5f));

        EditConfig(maxOffsetDistance: 1.5f, followSpeed: 2f, smoothTime: 0.3f, orthographicSize: 9f, safeMargin: 0.2f);
        _localPlayer.transform.position = new Vector3(110f, 5f, 0f);
        float before = _cameraObject.transform.position.x;
        _controller.UpdateCamera(0.1f);

        float moved = _cameraObject.transform.position.x - before;
        Assert.That(moved, Is.GreaterThan(0f));
        Assert.That(moved, Is.LessThanOrEqualTo(2f * 0.1f + Tolerance));
    }

    [Test]
    public void UpdateCamera_PlayerFollowAndSmoothingPreferences_OverrideConfig()
    {
        GameplayCameraPreferences.Set(GameplayCameraPreferences.Setting.FollowSpeed, 5f, _config);
        GameplayCameraPreferences.Set(GameplayCameraPreferences.Setting.SmoothTime, 0.5f, _config);
        _controller.SetTarget(_localPlayer.transform, followCursor: true);
        _localPlayer.transform.position = new Vector3(110f, 5f, 0f);

        _controller.UpdateCamera(0.1f);

        float moved = _cameraObject.transform.position.x - 10f;
        Assert.That(moved, Is.GreaterThan(0f));
        Assert.That(moved, Is.LessThanOrEqualTo(5f * 0.1f + Tolerance));
    }

    [Test]
    public void UpdateCamera_PreferencesReset_ReturnsToConfigValues()
    {
        _controller.SetTarget(_localPlayer.transform, followCursor: true);
        _cursor.Viewport = new Vector2(1f, 0.5f);
        GameplayCameraPreferences.Set(GameplayCameraPreferences.Setting.MaxOffsetDistance, 1f, _config);
        _controller.UpdateCamera(1f);
        AssertCameraAt(new Vector2(11f, 5f));

        GameplayCameraPreferences.ResetAll();
        _controller.UpdateCamera(1f);

        AssertCameraAt(new Vector2(14f, 5f));
    }

    [Test]
    public void UpdateCamera_FollowSpeed_CapsMovementPerFrame()
    {
        EditConfig(maxOffsetDistance: 4f, followSpeed: 2f, smoothTime: 0.3f, orthographicSize: 9f, safeMargin: 0.2f);
        _controller.SetTarget(_localPlayer.transform, followCursor: true);
        _localPlayer.transform.position = new Vector3(110f, 5f, 0f);

        _controller.UpdateCamera(0.1f);

        float moved = _cameraObject.transform.position.x - 10f;
        Assert.That(moved, Is.GreaterThan(0f));
        Assert.That(moved, Is.LessThanOrEqualTo(2f * 0.1f + Tolerance));
    }

    [Test]
    public void UpdateCamera_SmoothTime_EasesTowardTarget()
    {
        EditConfig(maxOffsetDistance: 4f, followSpeed: 1000f, smoothTime: 0.5f, orthographicSize: 9f, safeMargin: 0.2f);
        _controller.SetTarget(_localPlayer.transform, followCursor: true);
        _localPlayer.transform.position = new Vector3(20f, 5f, 0f);

        _controller.UpdateCamera(0.016f);

        float x = _cameraObject.transform.position.x;
        Assert.That(x, Is.GreaterThan(10f));
        Assert.That(x, Is.LessThan(20f));
    }

    [Test]
    public void UpdateCamera_Shake_IsAppliedOnTopWithoutDriftingTheFollowPosition()
    {
        EditConfig(maxOffsetDistance: 4f, followSpeed: 1000f, smoothTime: 0.2f, orthographicSize: 9f, safeMargin: 0.2f);
        _controller.SetTarget(_localPlayer.transform, followCursor: true);
        _shake.RequestDirectionalImpulse(new Vector2(1f, 0.5f), 1f);
        _shake.UpdateShake(0.01f);
        Vector3 shakeOffset = _shake.ShakeOffset;
        Assume.That(shakeOffset.sqrMagnitude, Is.GreaterThan(0f));

        _controller.UpdateCamera(0.016f);
        AssertCameraAt(new Vector2(10f + shakeOffset.x, 5f + shakeOffset.y));

        _shake.UpdateShake(10f);
        Assume.That(_shake.ShakeOffset, Is.EqualTo(Vector3.zero));
        _controller.UpdateCamera(0.016f);

        AssertCameraAt(new Vector2(10f, 5f));
    }

    [Test]
    public void SetTarget_SpectatedTeammateWithoutFollowCursor_SnapsAndIgnoresCursor()
    {
        _controller.SetTarget(_localPlayer.transform, followCursor: true);
        _cursor.Viewport = new Vector2(1f, 1f);
        _controller.UpdateCamera(1f);

        _controller.ClearTarget(_localPlayer.transform);
        _controller.SetTarget(_teammate.transform);
        AssertCameraAt(new Vector2(-20f, 30f));

        _controller.UpdateCamera(1f);
        AssertCameraAt(new Vector2(-20f, 30f));
    }

    [Test]
    public void UpdateCamera_CursorNearMapEdge_ViewStaysInsideBounds()
    {
        UseMapBounds(new Rect(-50f, -40f, 100f, 80f));
        _localPlayer.transform.position = new Vector3(33f, 5f, 0f);
        _controller.SetTarget(_localPlayer.transform, followCursor: true);
        _cursor.Viewport = new Vector2(1f, 0.5f);

        _controller.UpdateCamera(1f);

        // Half view width at ortho 9 and aspect 16:9 is 16; the map ends at x=50.
        AssertCameraAt(new Vector2(34f, 5f));
    }

    [Test]
    public void SetTarget_SnapNearMapEdge_IsClamped()
    {
        UseMapBounds(new Rect(-50f, -40f, 100f, 80f));
        _localPlayer.transform.position = new Vector3(48f, -39f, 0f);

        _controller.SetTarget(_localPlayer.transform, followCursor: true);

        AssertCameraAt(new Vector2(34f, -31f));
    }

    [Test]
    public void SetTarget_SpectatedTeammateNearMapEdge_IsClamped()
    {
        UseMapBounds(new Rect(-50f, -40f, 100f, 80f));
        _teammate.transform.position = new Vector3(-49f, 38f, 0f);

        _controller.SetTarget(_teammate.transform);
        AssertCameraAt(new Vector2(-34f, 31f));

        _controller.UpdateCamera(1f);
        AssertCameraAt(new Vector2(-34f, 31f));
    }

    [Test]
    public void UpdateCamera_MapSmallerThanViewOnAxis_CentersOnThatAxis()
    {
        UseMapBounds(new Rect(0f, -40f, 12f, 80f));
        _localPlayer.transform.position = new Vector3(10f, 5f, 0f);

        _controller.SetTarget(_localPlayer.transform, followCursor: true);
        _controller.UpdateCamera(1f);

        AssertCameraAt(new Vector2(6f, 5f));
    }

    [Test]
    public void UpdateCamera_OrthographicSizeGrowsAtRuntime_ReClampsToBounds()
    {
        UseMapBounds(new Rect(-50f, -40f, 100f, 80f));
        _localPlayer.transform.position = new Vector3(34f, 5f, 0f);
        _controller.SetTarget(_localPlayer.transform, followCursor: true);
        AssertCameraAt(new Vector2(34f, 5f));

        EditConfig(maxOffsetDistance: 4f, followSpeed: 1000f, smoothTime: 0f, orthographicSize: 12f, safeMargin: 0.2f);
        _controller.UpdateCamera(1f);

        AssertCameraAt(new Vector2(50f - 12f * Aspect, 5f));
    }

    [Test]
    public void SetTarget_FollowCursorFalseOnSameTarget_StopsCursorOffset()
    {
        _controller.SetTarget(_localPlayer.transform, followCursor: true);
        _cursor.Viewport = new Vector2(1f, 0.5f);
        _controller.UpdateCamera(1f);

        _controller.SetTarget(_localPlayer.transform);
        _controller.UpdateCamera(1f);

        AssertCameraAt(new Vector2(10f, 5f));
    }

    [Test]
    public void SetTarget_ConfigFixedOffset_ShiftsTheFollowedCenter()
    {
        EditConfigVector("_offset", new Vector2(2f, -3f));

        _controller.SetTarget(_localPlayer.transform, followCursor: true);

        AssertCameraAt(new Vector2(12f, 2f));
    }

    [Test]
    public void UpdateCamera_ConfigFixedOffsetEditedAtRuntime_AppliesOnNextUpdate()
    {
        _controller.SetTarget(_localPlayer.transform, followCursor: true);
        AssertCameraAt(new Vector2(10f, 5f));

        EditConfigVector("_offset", new Vector2(-1.5f, 4f));
        _controller.UpdateCamera(1f);

        AssertCameraAt(new Vector2(8.5f, 9f));
    }

    [Test]
    public void SetTarget_ConfigSnapDisabled_DoesNotSnapAndEasesTowardTarget()
    {
        EditConfig(maxOffsetDistance: 4f, followSpeed: 1000f, smoothTime: 0.5f, orthographicSize: 9f, safeMargin: 0.2f);
        EditConfigBool("_snapOnTargetAssigned", false);

        _controller.SetTarget(_localPlayer.transform, followCursor: true);
        AssertCameraAt(new Vector2(0f, 0f));

        _controller.UpdateCamera(0.016f);

        float x = _cameraObject.transform.position.x;
        Assert.That(x, Is.GreaterThan(0f));
        Assert.That(x, Is.LessThan(10f));
    }

    [Test]
    public void SetTarget_ConfigSnapEnabled_SnapsImmediately()
    {
        EditConfig(maxOffsetDistance: 4f, followSpeed: 1000f, smoothTime: 0.5f, orthographicSize: 9f, safeMargin: 0.2f);
        EditConfigBool("_snapOnTargetAssigned", true);

        _controller.SetTarget(_localPlayer.transform, followCursor: true);

        AssertCameraAt(new Vector2(10f, 5f));
    }

    [Test]
    public void SetTarget_ConfigSnapEditedAtRuntime_AppliesOnNextTargetAssignment()
    {
        EditConfigBool("_snapOnTargetAssigned", false);
        _controller.SetTarget(_localPlayer.transform, followCursor: true);
        AssertCameraAt(new Vector2(0f, 0f));

        EditConfigBool("_snapOnTargetAssigned", true);
        _controller.ClearTarget(_localPlayer.transform);
        _controller.SetTarget(_teammate.transform);

        AssertCameraAt(new Vector2(-20f, 30f));
    }

    // --- Sprint look-ahead (presentation only) ---

    private const float Frame = 1f / 60f;
    private bool _sprinting;

    private void StartFollowingLocalPlayer(float lookAheadSmoothTime = 0f)
    {
        EditConfigField("_sprintLookAheadSmoothTime", lookAheadSmoothTime);
        _controller.SetTarget(_localPlayer.transform, followCursor: true);
        _controller.SetSprintSource(() => _sprinting);
    }

    private void MovePlayerAndUpdate(Vector2 delta, float deltaTime = Frame)
    {
        _localPlayer.transform.position += new Vector3(delta.x, delta.y, 0f);
        _controller.UpdateCamera(deltaTime);
    }

    private float LeadX()
    {
        return _cameraObject.transform.position.x - _localPlayer.transform.position.x;
    }

    [Test]
    public void UpdateCamera_SprintingWhileMoving_CameraLeadsInMovementDirectionByConfiguredDistance()
    {
        StartFollowingLocalPlayer();
        _sprinting = true;

        MovePlayerAndUpdate(new Vector2(0.1f, 0f));

        AssertCameraAt(new Vector2(10f + 0.1f + 1f, 5f));
    }

    [Test]
    public void UpdateCamera_MovingWithoutSprinting_HasNoLookAhead()
    {
        StartFollowingLocalPlayer();
        _sprinting = false;

        MovePlayerAndUpdate(new Vector2(0.1f, 0f));

        AssertCameraAt(new Vector2(10.1f, 5f));
    }

    [Test]
    public void UpdateCamera_LookAheadDistanceZero_IsDisabled()
    {
        StartFollowingLocalPlayer();
        EditConfigField("_sprintLookAheadDistance", 0f);
        _sprinting = true;

        MovePlayerAndUpdate(new Vector2(0.1f, 0f));

        AssertCameraAt(new Vector2(10.1f, 5f));
    }

    [Test]
    public void UpdateCamera_SprintingWithoutObservedMotion_HasNoLookAhead()
    {
        StartFollowingLocalPlayer();
        _sprinting = true;

        _controller.UpdateCamera(Frame);
        _controller.UpdateCamera(Frame);

        AssertCameraAt(new Vector2(10f, 5f));
    }

    [Test]
    public void UpdateCamera_SpectatedTarget_HasNoLookAhead()
    {
        _controller.SetTarget(_teammate.transform);
        _controller.SetSprintSource(() => true);

        _teammate.transform.position += new Vector3(0.1f, 0f, 0f);
        _controller.UpdateCamera(Frame);

        AssertCameraAt(new Vector2(-19.9f, 30f));
    }

    [Test]
    public void UpdateCamera_LookAheadDiagonal_LeadsAlongNormalizedDirection()
    {
        StartFollowingLocalPlayer();
        _sprinting = true;

        MovePlayerAndUpdate(new Vector2(0.06f, 0.08f));

        AssertCameraAt(new Vector2(10.06f + 0.6f, 5.08f + 0.8f));
    }

    [Test]
    public void UpdateCamera_CursorPlusLookAhead_IsClampedToMaxOffsetDistance()
    {
        StartFollowingLocalPlayer();
        _sprinting = true;
        _cursor.Viewport = new Vector2(0.5f, 1f);

        MovePlayerAndUpdate(new Vector2(0.1f, 0f));

        // Cursor alone is (0, 4); adding the (1, 0) look-ahead exceeds the 4 unit maximum, so the sum is scaled back.
        Vector2 expectedOffset = new Vector2(1f, 4f).normalized * 4f;
        AssertCameraAt(new Vector2(10.1f + expectedOffset.x, 5f + expectedOffset.y));
    }

    [Test]
    public void UpdateCamera_PlayerMaxOffsetPreferenceZero_AlsoSuppressesLookAhead()
    {
        GameplayCameraPreferences.Set(GameplayCameraPreferences.Setting.MaxOffsetDistance, 0f, _config);
        StartFollowingLocalPlayer();
        _sprinting = true;

        MovePlayerAndUpdate(new Vector2(0.1f, 0f));

        AssertCameraAt(new Vector2(10.1f, 5f));
    }

    [Test]
    public void UpdateCamera_LookAheadNearMapEdge_ViewStaysInsideBounds()
    {
        UseMapBounds(new Rect(-50f, -40f, 100f, 80f));
        _localPlayer.transform.position = new Vector3(33.5f, 5f, 0f);
        StartFollowingLocalPlayer();
        _sprinting = true;

        MovePlayerAndUpdate(new Vector2(0.1f, 0f));

        // Half view width at ortho 9 and aspect 16:9 is 16; the map ends at x=50.
        AssertCameraAt(new Vector2(34f, 5f));
    }

    [Test]
    public void UpdateCamera_LookAheadSmoothTime_EasesInThenOutWhenSprintEnds()
    {
        StartFollowingLocalPlayer(lookAheadSmoothTime: 0.25f);
        _sprinting = true;

        MovePlayerAndUpdate(new Vector2(0.1f, 0f));
        float firstFrameLead = LeadX() - 0f;
        Assert.That(firstFrameLead, Is.GreaterThan(0f).And.LessThan(0.5f), "eases in instead of snapping");

        for (int frame = 0; frame < 120; frame++)
        {
            MovePlayerAndUpdate(new Vector2(0.1f, 0f));
        }

        Assert.That(LeadX(), Is.EqualTo(1f).Within(0.02f), "converges on the configured distance");

        _sprinting = false;
        MovePlayerAndUpdate(new Vector2(0.0667f, 0f));
        Assert.That(LeadX(), Is.GreaterThan(0.5f), "eases out instead of snapping back");

        for (int frame = 0; frame < 120; frame++)
        {
            MovePlayerAndUpdate(new Vector2(0.0667f, 0f));
        }

        Assert.That(LeadX(), Is.EqualTo(0f).Within(0.02f), "returns to zero after the sprint ends");
    }

    [Test]
    public void UpdateCamera_RenderPositionRepeatedBetweenTicks_KeepsTheLastObservedDirection()
    {
        StartFollowingLocalPlayer();
        _sprinting = true;
        MovePlayerAndUpdate(new Vector2(0.1f, 0f));

        _controller.UpdateCamera(Frame);
        _controller.UpdateCamera(Frame);

        Assert.That(LeadX(), Is.EqualTo(1f).Within(Tolerance));
    }

    [Test]
    public void UpdateCamera_StoppedWhileSprintFlagStillSet_LookAheadReleases()
    {
        StartFollowingLocalPlayer();
        _sprinting = true;
        MovePlayerAndUpdate(new Vector2(0.1f, 0f));

        for (int frame = 0; frame < 60; frame++)
        {
            _controller.UpdateCamera(Frame);
        }

        Assert.That(LeadX(), Is.EqualTo(0f).Within(Tolerance));
    }

    [Test]
    public void UpdateCamera_TeleportSnapWhileSprinting_DoesNotChangeLookAheadDirection()
    {
        EditConfigField("_followSpeed", 100000f);
        StartFollowingLocalPlayer();
        _sprinting = true;
        MovePlayerAndUpdate(new Vector2(0.1f, 0f));

        MovePlayerAndUpdate(new Vector2(0f, 40f));

        Assert.That(LeadX(), Is.EqualTo(1f).Within(Tolerance), "still leads to the right, not toward the teleport");
    }

    [Test]
    public void SetTarget_NewTarget_ResetsLookAheadAndSprintSource()
    {
        StartFollowingLocalPlayer();
        _sprinting = true;
        MovePlayerAndUpdate(new Vector2(0.1f, 0f));

        _controller.ClearTarget(_localPlayer.transform);
        _controller.SetTarget(_localPlayer.transform, followCursor: true);
        MovePlayerAndUpdate(new Vector2(0.1f, 0f));

        AssertCameraAt(new Vector2(10.2f, 5f));
    }

    [TestCase(360f)]
    [TestCase(240f)]
    [TestCase(144f)]
    [TestCase(60f)]
    public void UpdateCamera_PlayerPositionSteppedOnNetworkTicks_KeepsLeadingAtAnyFrameRate(float fps)
    {
        StartFollowingLocalPlayer();
        _sprinting = true;
        float originX = _localPlayer.transform.position.x;
        float deltaTime = 1f / fps;
        int frames = Mathf.RoundToInt(fps);

        for (int frame = 1; frame <= frames; frame++)
        {
            float time = frame * deltaTime;
            // Sprint speed 6 u/s, positions only change on 64 Hz ticks; the frame where a tick lands must not read as a snap.
            float x = originX + 6f * Mathf.Floor(time * 64f + 1e-4f) / 64f;
            _localPlayer.transform.position = new Vector3(x, 5f, 0f);
            _controller.UpdateCamera(deltaTime);

            if (time > 0.1f)
            {
                Assert.That(LeadX(), Is.EqualTo(1f).Within(0.01f), $"frame {frame} at {fps} fps");
            }
        }
    }

    [Test]
    public void UpdateCamera_CursorPlusVerticalLookAhead_KeepsTheTargetInsideTheSafeAreaOnThatAxis()
    {
        EditConfig(maxOffsetDistance: 20f, followSpeed: 1000f, smoothTime: 0f, orthographicSize: 9f, safeMargin: 0.2f);
        StartFollowingLocalPlayer();
        _sprinting = true;
        _cursor.Viewport = new Vector2(0.5f, 1f);

        MovePlayerAndUpdate(new Vector2(0f, 0.1f));

        // The cursor alone already reaches the safe limit (half height 9 x (1 - 0.2) = 7.2); the sum stays within 20,
        // so only the per-axis safe-area clamp can keep the look-ahead from pushing the player closer to the screen edge.
        AssertCameraAt(new Vector2(10f, 5.1f + 7.2f));
    }

    [Test]
    public void UpdateCamera_CursorPlusHorizontalLookAhead_KeepsTheTargetInsideTheSafeAreaOnThatAxis()
    {
        EditConfig(maxOffsetDistance: 20f, followSpeed: 1000f, smoothTime: 0f, orthographicSize: 9f, safeMargin: 0.2f);
        StartFollowingLocalPlayer();
        _sprinting = true;
        _cursor.Viewport = new Vector2(1f, 0.5f);

        MovePlayerAndUpdate(new Vector2(0.1f, 0f));

        // Half width at ortho 9 and aspect 16:9 is 16, so the safe limit is 16 x 0.8 = 12.8.
        AssertCameraAt(new Vector2(10.1f + 12.8f, 5f));
    }

    [Test]
    public void UpdateCamera_CursorPlusLookAheadInsideTheSafeArea_IsUnchanged()
    {
        EditConfig(maxOffsetDistance: 4f, followSpeed: 1000f, smoothTime: 0f, orthographicSize: 9f, safeMargin: 0.2f);
        StartFollowingLocalPlayer();
        _sprinting = true;
        _cursor.Viewport = new Vector2(0.75f, 0.5f);

        MovePlayerAndUpdate(new Vector2(0.1f, 0f));

        // Cursor halfway to the edge (offset 1.77 after the dead zone) plus the 1 unit look-ahead stays well inside 12.8.
        float cursorX = 4f * ((0.5f - 0.1f) / (1f - 0.1f));
        AssertCameraAt(new Vector2(10.1f + cursorX + 1f, 5f));
    }

    private void EditConfigVector(string field, Vector2 value)
    {
        var configObject = new SerializedObject(_config);
        configObject.FindProperty(field).vector2Value = value;
        configObject.ApplyModifiedPropertiesWithoutUndo();
    }

    private void EditConfigBool(string field, bool value)
    {
        var configObject = new SerializedObject(_config);
        configObject.FindProperty(field).boolValue = value;
        configObject.ApplyModifiedPropertiesWithoutUndo();
    }

    private void UseMapBounds(Rect worldBounds)
    {
        _boundsObject = new GameObject("MapBoundsUnderTest");
        CameraMapBounds bounds = _boundsObject.AddComponent<CameraMapBounds>();
        var boundsObject = new SerializedObject(bounds);
        boundsObject.FindProperty("_worldBounds").rectValue = worldBounds;
        boundsObject.ApplyModifiedPropertiesWithoutUndo();

        var controllerObject = new SerializedObject(_controller);
        controllerObject.FindProperty("_mapBounds").objectReferenceValue = bounds;
        controllerObject.ApplyModifiedPropertiesWithoutUndo();
    }

    private void EditConfig(float maxOffsetDistance, float followSpeed, float smoothTime, float orthographicSize, float safeMargin)
    {
        var configObject = new SerializedObject(_config);
        configObject.FindProperty("_maxOffsetDistance").floatValue = maxOffsetDistance;
        configObject.FindProperty("_followSpeed").floatValue = followSpeed;
        configObject.FindProperty("_smoothTime").floatValue = smoothTime;
        configObject.FindProperty("_orthographicSize").floatValue = orthographicSize;
        configObject.FindProperty("_safeMargin").floatValue = safeMargin;
        configObject.ApplyModifiedPropertiesWithoutUndo();
    }

    private void EditConfigField(string field, float value)
    {
        var configObject = new SerializedObject(_config);
        configObject.FindProperty(field).floatValue = value;
        configObject.ApplyModifiedPropertiesWithoutUndo();
    }

    private void AssertCameraAt(Vector2 expected)
    {
        Vector3 position = _cameraObject.transform.position;
        Assert.That(position.x, Is.EqualTo(expected.x).Within(Tolerance), "camera x");
        Assert.That(position.y, Is.EqualTo(expected.y).Within(Tolerance), "camera y");
    }

    private void InvokeLifecycle(string methodName)
    {
        MethodInfo method = typeof(LocalCameraController).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(method, Is.Not.Null);
        method.Invoke(_controller, null);
    }

    private sealed class FakeCursorSource : ICameraCursorSource
    {
        public bool Available = true;
        public Vector2 Viewport = new(0.5f, 0.5f);

        public bool TryGetCursorViewport(Camera camera, out Vector2 viewport)
        {
            viewport = Viewport;
            return Available;
        }
    }
}
