#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;

public sealed class TownPartyLocalAuthorityPlayModeTests
{
    private const string SocialPlayerPrefabGuid = "b58bec13d63beb74ca61349f7d983c36";
    private const string TownRaidNpcPrefabGuid = "a9ffa00805946954c9c2e987819f1857";
    private NetworkRunner _runner;
    private Tests.PlayMode.PlayModeMerchantComposition _identity;

    [UnityTearDown]
    public IEnumerator TearDown()
    {
        _identity?.Dispose();
        _identity = null;
        LogAssert.ignoreFailingMessages = false;
        if (_runner != null && _runner.IsRunning)
        {
            var shutdown = _runner.Shutdown();
            while (!shutdown.IsCompleted) yield return null;
        }
        if (_runner != null) UnityEngine.Object.DestroyImmediate(_runner.gameObject);
    }

    // FIX-17: the rejection raced the ticket registration; the player used to stay without a Party until a new login.
    [UnityTest]
    public IEnumerator LocalPlayer_RejectedOnce_StillGetsItsSoloParty()
    {
        LogAssert.ignoreFailingMessages = true;
        var runnerObject = new GameObject("TownPartyLocalAuthorityRunner");
        _runner = runnerObject.AddComponent<NetworkRunner>();
        runnerObject.AddComponent<EntityRegistry>();
        runnerObject.AddComponent<LocalInputContext>();
        runnerObject.AddComponent<TownRaidPreparationDirectoryContext>();
        runnerObject.AddComponent<TownPartyDirectoryContext>();
        runnerObject.AddComponent<TownSenderIdentityContext>();
        var joinContext = runnerObject.AddComponent<LocalPlayerJoinContext>();
        // The Party directory only serves senders whose Town session ticket verifies, so the fixture composes one.
        _identity = new Tests.PlayMode.PlayModeMerchantComposition(0);
        ProfileId localProfile = _identity.ProfileId;
        joinContext.Initialize(new PlayerJoinData(localProfile));

        var start = _runner.StartGame(new StartGameArgs
        {
            GameMode = GameMode.Single,
            SessionName = $"town-party-{Guid.NewGuid():N}",
            SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
            ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
        });
        while (!start.IsCompleted) yield return null;
        Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());

        NetworkObject npcPrefab = LoadPrefab(TownRaidNpcPrefabGuid);
        NetworkObject playerPrefab = LoadPrefab(SocialPlayerPrefabGuid);
        NetworkObject npc = _runner.Spawn(npcPrefab);
        NetworkObject localPlayer = _runner.Spawn(playerPrefab, Vector3.zero, Quaternion.identity, _runner.LocalPlayer);
        _runner.SetPlayerObject(_runner.LocalPlayer, localPlayer);

        TownPartyDirectory directory = npc.GetComponent<TownPartyDirectory>();
        int framesRemaining = 120;
        while (!directory.TryGetParty(localProfile, out _) && framesRemaining-- > 0) yield return null;
        Assert.That(directory.TryGetParty(localProfile, out _), Is.True);

        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object parties = typeof(TownPartyDirectory).GetProperty("Parties", flags).GetValue(directory);
        parties.GetType().GetMethod("Set").Invoke(parties, new object[] { 0, default(TownPartyNetworkEntry) });
        Assert.That(directory.TryGetParty(localProfile, out _), Is.False);
        typeof(TownPartyDirectory).GetMethod("RPC_ReceiveIdentityError", flags)
            .Invoke(directory, new object[] { _runner.LocalPlayer });

        float deadline = Time.realtimeSinceStartup + 5f;
        while (!directory.TryGetParty(localProfile, out _) && Time.realtimeSinceStartup < deadline) yield return null;

        Assert.That(directory.TryGetParty(localProfile, out _), Is.True);
        Assert.That(directory.LocalIdentityErrorMessage, Is.Null);
    }

    [UnityTest]
    public IEnumerator LocalPlayer_GetsSoloPartyAndOnlyInputAuthorityShowsPartyHud()
    {
        LogAssert.ignoreFailingMessages = true;
        var runnerObject = new GameObject("TownPartyLocalAuthorityRunner");
        _runner = runnerObject.AddComponent<NetworkRunner>();
        runnerObject.AddComponent<EntityRegistry>();
        runnerObject.AddComponent<LocalInputContext>();
        runnerObject.AddComponent<TownRaidPreparationDirectoryContext>();
        runnerObject.AddComponent<TownPartyDirectoryContext>();
        runnerObject.AddComponent<TownSenderIdentityContext>();
        var joinContext = runnerObject.AddComponent<LocalPlayerJoinContext>();
        // The Party directory only serves senders whose Town session ticket verifies, so the fixture composes one.
        _identity = new Tests.PlayMode.PlayModeMerchantComposition(0);
        ProfileId localProfile = _identity.ProfileId;
        joinContext.Initialize(new PlayerJoinData(localProfile));

        var start = _runner.StartGame(new StartGameArgs
        {
            GameMode = GameMode.Single,
            SessionName = $"town-party-{Guid.NewGuid():N}",
            SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
            ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
        });
        while (!start.IsCompleted) yield return null;
        Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());

        NetworkObject npcPrefab = LoadPrefab(TownRaidNpcPrefabGuid);
        NetworkObject playerPrefab = LoadPrefab(SocialPlayerPrefabGuid);
        NetworkObject npc = _runner.Spawn(npcPrefab);
        NetworkObject localPlayer = _runner.Spawn(playerPrefab, Vector3.zero, Quaternion.identity, _runner.LocalPlayer);
        _runner.SetPlayerObject(_runner.LocalPlayer, localPlayer);
        NetworkObject proxy = _runner.Spawn(playerPrefab, Vector3.right, Quaternion.identity, PlayerRef.None);

        TownPartyDirectory directory = npc.GetComponent<TownPartyDirectory>();
        int framesRemaining = 120;
        while (!directory.TryGetParty(localProfile, out _) && framesRemaining-- > 0) yield return null;

        Assert.That(directory.TryGetParty(localProfile, out TownPartySnapshot party), Is.True);
        Assert.That(party.Members, Is.EqualTo(new[] { localProfile }));
        for (int frame = 0; frame < 10; frame++) yield return null;

        Assert.That(
            localPlayer.GetComponentInChildren<TownPartyHudView>(true).gameObject.activeSelf,
            Is.False,
            "A solo party is not an active party: its HUD must stay hidden.");
        Assert.That(proxy.GetComponentInChildren<TownPartyHudView>(true).gameObject.activeSelf, Is.False);
    }

    private NetworkObject LoadPrefab(string guid)
    {
        NetworkPrefabId prefabId = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid));
        return _runner.Config.PrefabTable.Load(prefabId, true);
    }
}
#endif
