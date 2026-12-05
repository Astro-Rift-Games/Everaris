#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;

/// <summary>
/// The preparation panel asks the Town party directory for every member's party on every Render while it is
/// open, so the membership lookup it uses must read the networked entries without allocating.
/// </summary>
public sealed class TownPartyDirectoryMembershipPlayModeTests
{
    private const string SocialPlayerPrefabGuid = "b58bec13d63beb74ca61349f7d983c36";
    private const string TownRaidNpcPrefabGuid = "a9ffa00805946954c9c2e987819f1857";
    private NetworkRunner _runner;
    private Tests.PlayMode.PlayModeMerchantComposition _identity;
    private TownPartyDirectory _directory;
    private ProfileId _localProfile;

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

    /// <summary>Starts a single-peer runner with the Town party directory and waits for the local solo party.</summary>
    private IEnumerator StartDirectory()
    {
        LogAssert.ignoreFailingMessages = true;
        var runnerObject = new GameObject("TownPartyMembershipRunner");
        _runner = runnerObject.AddComponent<NetworkRunner>();
        runnerObject.AddComponent<EntityRegistry>();
        runnerObject.AddComponent<LocalInputContext>();
        runnerObject.AddComponent<TownRaidPreparationDirectoryContext>();
        runnerObject.AddComponent<TownPartyDirectoryContext>();
        runnerObject.AddComponent<TownSenderIdentityContext>();
        var joinContext = runnerObject.AddComponent<LocalPlayerJoinContext>();
        _identity = new Tests.PlayMode.PlayModeMerchantComposition(0);
        _localProfile = _identity.ProfileId;
        joinContext.Initialize(new PlayerJoinData(_localProfile));

        var start = _runner.StartGame(new StartGameArgs
        {
            GameMode = GameMode.Single,
            SessionName = $"town-party-membership-{Guid.NewGuid():N}",
            SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
            ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
        });
        while (!start.IsCompleted) yield return null;
        Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());

        NetworkObject npc = _runner.Spawn(LoadPrefab(TownRaidNpcPrefabGuid));
        NetworkObject localPlayer = _runner.Spawn(LoadPrefab(SocialPlayerPrefabGuid), Vector3.zero, Quaternion.identity, _runner.LocalPlayer);
        _runner.SetPlayerObject(_runner.LocalPlayer, localPlayer);

        _directory = npc.GetComponent<TownPartyDirectory>();
        int framesRemaining = 120;
        while (!_directory.TryGetParty(_localProfile, out _) && framesRemaining-- > 0) yield return null;
        Assert.That(_directory.TryGetParty(_localProfile, out _), Is.True);
    }

    [UnityTest]
    public IEnumerator PartyMembership_MatchesTheSnapshotAndNeverAllocates()
    {
        yield return StartDirectory();
        TownPartyDirectory directory = _directory;
        ProfileId localProfile = _localProfile;
        Assert.That(directory.TryGetParty(localProfile, out TownPartySnapshot party), Is.True);

        Assert.That(directory.TryGetPartyMembership(localProfile, out int partyId, out int memberCount), Is.True);
        Assert.That(partyId, Is.EqualTo(party.PartyId));
        Assert.That(memberCount, Is.EqualTo(party.Members.Count));

        Assert.That(directory.TryGetPartyMembership(new ProfileId("not-a-member"), out partyId, out memberCount), Is.False);
        Assert.That(partyId, Is.Zero);
        Assert.That(memberCount, Is.Zero);
        Assert.That(directory.TryGetPartyMembership(default, out partyId, out memberCount), Is.False);

        // GC.GetAllocatedBytesForCurrentThread is not implemented by this Mono runtime (always 0), so the probe
        // watches the managed heap between collections: the snapshot copy must show growth, the lookup none.
        directory.TryGetParty(localProfile, out _);
        directory.TryGetPartyMembership(localProfile, out _, out _);
        long snapshotGrowth = BestHeapGrowth(() => directory.TryGetParty(localProfile, out _));
        Assert.That(snapshotGrowth, Is.GreaterThan(0), "The heap probe must observe the snapshot copy allocating.");
        long membershipGrowth = BestHeapGrowth(() => directory.TryGetPartyMembership(localProfile, out _, out _));
        Assert.That(membershipGrowth, Is.Zero, "TryGetPartyMembership must not allocate.");
    }

    [UnityTest]
    public IEnumerator PartyMembership_DuoBranchReportsBothMembersAndRefusesAnInvalidEntry()
    {
        yield return StartDirectory();
        var partner = new ProfileId("partner-profile-0000000000000001");
        Assert.That(_directory.TryGetParty(_localProfile, out TownPartySnapshot solo), Is.True);

        // A Duo cannot be formed through the directory without a second verified peer, so the networked entry is
        // written directly, with the State Authority, and read back in the same frame (before any simulation tick).
        PropertyInfo partiesProperty = typeof(TownPartyDirectory).GetProperty(
            "Parties", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(partiesProperty, Is.Not.Null, "TownPartyDirectory.Parties");
        object parties = partiesProperty.GetValue(_directory);
        MethodInfo set = parties.GetType().GetMethod("Set");
        MethodInfo get = parties.GetType().GetMethod("Get", new[] { typeof(int) });
        int slot = -1;
        TownPartyNetworkEntry entry = default;
        for (int index = 0; index < RaidSessionRules.MaxParticipants && slot < 0; index++)
        {
            var candidate = (TownPartyNetworkEntry)get.Invoke(parties, new object[] { index });
            if (candidate.IsOccupied && candidate.PartyId == solo.PartyId)
            {
                slot = index;
                entry = candidate;
            }
        }

        Assert.That(slot, Is.GreaterThanOrEqualTo(0), "the local solo party entry");
        TownPartyNetworkEntry original = entry;
        entry.MemberCount = 2;
        entry.SecondMemberProfileId = partner.Value;
        set.Invoke(parties, new object[] { slot, entry });

        Assert.That(_directory.TryGetPartyMembership(partner, out int partnerParty, out int partnerCount), Is.True);
        Assert.That(partnerParty, Is.EqualTo(solo.PartyId));
        Assert.That(partnerCount, Is.EqualTo(2));
        Assert.That(_directory.TryGetPartyMembership(_localProfile, out int localParty, out int localCount), Is.True);
        Assert.That(localParty, Is.EqualTo(solo.PartyId));
        Assert.That(localCount, Is.EqualTo(2));

        // The same structural verdict as TownPartyRules.IsValid: a Duo without a second member id is not a party.
        entry.SecondMemberProfileId = string.Empty;
        set.Invoke(parties, new object[] { slot, entry });
        Assert.That(_directory.TryGetPartyMembership(_localProfile, out int brokenParty, out int brokenCount), Is.False);
        Assert.That(brokenParty, Is.Zero);
        Assert.That(brokenCount, Is.Zero);

        set.Invoke(parties, new object[] { slot, original });
        Assert.That(_directory.TryGetPartyMembership(_localProfile, out _, out int restoredCount), Is.True);
        Assert.That(restoredCount, Is.EqualTo(1));
    }

    /// <summary>Smallest heap growth over several 500-call batches that ran without a collection; -1 when none did.</summary>
    private static long BestHeapGrowth(Action call)
    {
        long best = -1;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            int collections = GC.CollectionCount(0);
            long before = GC.GetTotalMemory(false);
            for (int index = 0; index < 500; index++) call();
            long growth = GC.GetTotalMemory(false) - before;
            if (GC.CollectionCount(0) != collections) continue;
            if (best < 0 || growth < best) best = growth;
        }

        return best;
    }

    private NetworkObject LoadPrefab(string guid)
    {
        NetworkPrefabId prefabId = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid));
        return _runner.Config.PrefabTable.Load(prefabId, true);
    }
}
#endif
