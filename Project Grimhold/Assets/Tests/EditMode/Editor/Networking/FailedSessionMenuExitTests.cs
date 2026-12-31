#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using TMPro;
using UnityEngine;

/// <summary>
/// FIX-17: with the network down, both the raid and the Town recovery fail and no runner is left. The player
/// used to stay in an empty scene; now the main menu explains it and offers to retry.
/// </summary>
public sealed class FailedSessionMenuExitTests
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;

    private readonly List<string> _loadedScenes = new();
    private GameObject _root;
    private SessionConnectionCoordinator _coordinator;

    [SetUp]
    public void SetUp()
    {
        _loadedScenes.Clear();
        _root = new GameObject(nameof(FailedSessionMenuExitTests));
        _coordinator = _root.AddComponent<SessionConnectionCoordinator>();
        SetField("_hubLauncher", _root.AddComponent<HubSessionLauncher>());
        SetField("_raidLauncher", _root.AddComponent<FusionSessionLauncher>());
        _coordinator.LoadSceneAction = _loadedScenes.Add;
        SetState(SessionConnectionState.Failed);
    }

    [TearDown]
    public void TearDown() => Object.DestroyImmediate(_root);

    [TestCase("Lobby-Town")]
    [TestCase("CatacombsMap")]
    public void FailedWithoutRunner_LeavesToTheMainMenuOnce(string scene)
    {
        _coordinator.ObserveFailedSession(scene);
        _coordinator.ObserveFailedSession(scene);

        Assert.That(_loadedScenes, Is.EqualTo(new[] { "MainMenu" }));
        Assert.That(_coordinator.State, Is.EqualTo(SessionConnectionState.Failed), "The menu's Town entry accepts Failed.");
    }

    [Test]
    public void FailedAgainAfterRetryingFromTheMenu_LeavesAgain()
    {
        _coordinator.ObserveFailedSession("CatacombsMap");
        _coordinator.ObserveFailedSession("MainMenu");
        _coordinator.ObserveFailedSession("Lobby-Town");

        Assert.That(_loadedScenes, Has.Count.EqualTo(2));
    }

    [Test]
    public void FailedInTheMainMenu_DoesNotReloadIt()
    {
        _coordinator.ObserveFailedSession("MainMenu");
        Assert.That(_loadedScenes, Is.Empty);
    }

    [Test]
    public void FailedWhileAnOperationRuns_Waits()
    {
        SetField("_operationActive", true);
        _coordinator.ObserveFailedSession("CatacombsMap");
        Assert.That(_loadedScenes, Is.Empty);
    }

    [TestCase(SessionConnectionState.Town)]
    [TestCase(SessionConnectionState.ReturningTown)]
    [TestCase(SessionConnectionState.Raid)]
    public void AnyOtherState_Stays(SessionConnectionState state)
    {
        SetState(state);
        _coordinator.ObserveFailedSession("CatacombsMap");
        Assert.That(_loadedScenes, Is.Empty);
    }

    [TestCase(SessionTransitionResult.ServiceUnavailable, SessionTransitionResult.ServiceUnavailable)]
    [TestCase(null, SessionTransitionResult.RecoveryFailed)]
    public void MainMenu_ExplainsTheFailureAndOffersToRetry(SessionTransitionResult? pending, SessionTransitionResult shown)
    {
        SetField("_pendingTransitionFailure", pending);
        MainMenuController menu = CreateMenu(out TextMeshProUGUI status);

        ShowSessionFailure(menu, _coordinator);

        SessionTransitionFailureText.TryGetMessage(shown, out string expected);
        Assert.That(status.text, Is.EqualTo(expected));
        Assert.That(menu.Flow.CanRetryTown, Is.True);
        Assert.That(_coordinator.HasPendingTransitionFailure, Is.False);
    }

    [Test]
    public void MainMenu_WithoutAFailedSession_ShowsNothing()
    {
        SetState(SessionConnectionState.MainMenu);
        MainMenuController menu = CreateMenu(out TextMeshProUGUI status);

        ShowSessionFailure(menu, _coordinator);
        ShowSessionFailure(menu, null);

        Assert.That(status.text, Is.Null.Or.Empty);
        Assert.That(menu.Flow.CanRetryTown, Is.False);
    }

    private MainMenuController CreateMenu(out TextMeshProUGUI status)
    {
        // Inactive owner avoids unrelated serialized button lifecycle requirements.
        var owner = new GameObject("Menu");
        owner.SetActive(false);
        owner.transform.SetParent(_root.transform);
        var label = new GameObject("Status", typeof(RectTransform));
        label.transform.SetParent(owner.transform);
        status = label.AddComponent<TextMeshProUGUI>();
        var menu = owner.AddComponent<MainMenuController>();
        typeof(MainMenuController).GetField("_statusText", Flags).SetValue(menu, status);
        return menu;
    }

    private static void ShowSessionFailure(MainMenuController menu, SessionConnectionCoordinator coordinator) =>
        typeof(MainMenuController).GetMethod("ShowSessionFailure", Flags).Invoke(menu, new object[] { coordinator });

    private void SetState(SessionConnectionState state) =>
        SetField("_stateMachine", new SessionConnectionStateMachine(state));

    private void SetField(string name, object value) =>
        typeof(SessionConnectionCoordinator).GetField(name, Flags).SetValue(_coordinator, value);
}
#endif
