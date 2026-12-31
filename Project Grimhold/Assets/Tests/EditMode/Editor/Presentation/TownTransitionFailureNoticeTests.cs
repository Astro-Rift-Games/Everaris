#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Reflection;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;

/// <summary>
/// FIX-17: a player whose launch failed after leaving Town comes back with every panel closed, so the
/// reason must be visible without opening one.
/// </summary>
public sealed class TownTransitionFailureNoticeTests
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;

    private GameObject _root;
    private GameObject _viewObject;
    private SessionConnectionCoordinator _coordinator;
    private TownRaidLossNoticePresenter _presenter;
    private TownRaidLossNoticeView _view;

    [SetUp]
    public void SetUp()
    {
        _root = new GameObject(nameof(TownTransitionFailureNoticeTests));
        _root.AddComponent<PlayerInputReader>();
        _coordinator = _root.AddComponent<SessionConnectionCoordinator>();
        SetField(_coordinator, "_stateMachine", new SessionConnectionStateMachine(SessionConnectionState.Town));
        _viewObject = Object.Instantiate(
            AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/UI/TownRaidLossNotice.prefab"));
        _view = _viewObject.GetComponentInChildren<TownRaidLossNoticeView>(true);
        _presenter = _root.AddComponent<TownRaidLossNoticePresenter>();
        SetField(_presenter, "_view", _view);
    }

    [TearDown]
    public void TearDown()
    {
        Object.DestroyImmediate(_viewObject);
        Object.DestroyImmediate(_root);
    }

    [Test]
    public void PendingFailureInTown_IsShownOnce()
    {
        SetField(_coordinator, "_pendingTransitionFailure", (SessionTransitionResult?)SessionTransitionResult.ConnectionFailed);

        _presenter.Observe(_coordinator);
        Assert.That(_view.IsOpen, Is.False, "An open preparation panel gets one frame to show it first.");
        _presenter.Observe(_coordinator);

        Assert.That(_view.IsOpen, Is.True);
        SessionTransitionFailureText.TryGetMessage(SessionTransitionResult.ConnectionFailed, out string expected);
        Assert.That(Text("_titleText"), Is.EqualTo("Volviste al pueblo"));
        Assert.That(Text("_bodyText"), Is.EqualTo(expected));
        Assert.That(Text("_itemsText"), Is.Empty);
        Assert.That(_coordinator.HasPendingTransitionFailure, Is.False);
    }

    [Test]
    public void FailureTakenByAnotherPanel_IsNotShown()
    {
        SetField(_coordinator, "_pendingTransitionFailure", (SessionTransitionResult?)SessionTransitionResult.ConnectionFailed);

        _presenter.Observe(_coordinator);
        _coordinator.TryConsumeLastTransitionFailure(out _);
        _presenter.Observe(_coordinator);

        Assert.That(_view.IsOpen, Is.False);
    }

    [Test]
    public void RaidThatNeverStarted_IsExplainedInTownEvenWhenNothingWasLost()
    {
        // The Host of a failed admission is refunded, so no loss notice reaches Town.
        SetField(_coordinator, "_raidStartFailed", true);
        typeof(SessionConnectionCoordinator).GetMethod("CompleteTownEntry", Flags)
            .Invoke(_coordinator, new object[] { null });

        _presenter.Observe(_coordinator);
        _presenter.Observe(_coordinator);

        Assert.That(_view.IsOpen, Is.True);
        SessionTransitionFailureText.TryGetMessage(SessionTransitionResult.ConnectionFailed, out string expected);
        Assert.That(Text("_bodyText"), Is.EqualTo(expected));
        Assert.That(_coordinator.HasPendingTransitionFailure, Is.False);
    }

    [Test]
    public void RaidThatNeverStarted_WithALossNotice_ShowsOnlyTheLoss()
    {
        var reservation = new PendingLoadoutReservation(
            "reservation-1", new[] { new StashItem(new LootId("RES_WITHERED_BONE"), 1, 0) });
        Assert.That(RaidLossNotice.TryCreate(RaidLossNoticeReason.RaidStartFailed, reservation,
            out RaidLossNotice notice, out string error), Is.True, error);
        ((RaidLossNoticeSlot)typeof(SessionConnectionCoordinator).GetField("_lossNotice", Flags)
            .GetValue(_coordinator)).Capture(notice);
        SetField(_coordinator, "_raidStartFailed", true);

        Assert.That(_coordinator.TryConsumePendingLossNotice(out _), Is.True);

        Assert.That(_coordinator.HasPendingTransitionFailure, Is.False);
    }

    private string Text(string field) =>
        ((TMP_Text)typeof(TownRaidLossNoticeView).GetField(field, Flags).GetValue(_view)).text;

    private static void SetField(object target, string name, object value) =>
        target.GetType().GetField(name, Flags).SetValue(target, value);
}
#endif
