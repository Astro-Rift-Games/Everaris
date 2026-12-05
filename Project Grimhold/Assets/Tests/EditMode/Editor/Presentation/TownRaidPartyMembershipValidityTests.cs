#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// The preparation panel resolves every member's Town party through <see cref="TownPartyDirectory.TryGetPartyMembership"/>
    /// on every Render, reading the networked entry in place. Its structural verdict must be the one
    /// <see cref="TownPartyRules.IsValid"/> gives the snapshot of the same entry, so the two cannot drift apart.
    /// </summary>
    public sealed class TownRaidPartyMembershipValidityTests
    {
        private const string A = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        private const string B = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        private const string C = "cccccccccccccccccccccccccccccccc";

        // host, members, party id, revision, expected verdict (both rules)
        [TestCase(A, new[] { A }, 1, 1, true, TestName = "Solo")]
        [TestCase(A, new[] { A, B }, 2, 1, true, TestName = "Duo, host first")]
        [TestCase(B, new[] { A, B }, 2, 1, true, TestName = "Duo, host second")]
        [TestCase("   ", new[] { "   " }, 3, 1, true, TestName = "Whitespace-only id is a valid ProfileId")]
        [TestCase(A, new[] { A, "  " }, 3, 1, true, TestName = "Whitespace-only partner is a valid ProfileId")]
        [TestCase("", new[] { A }, 1, 1, false, TestName = "Empty host")]
        [TestCase(A, new[] { "" }, 1, 1, false, TestName = "Empty first member")]
        [TestCase(A, new[] { A, "" }, 1, 1, false, TestName = "Empty second member")]
        [TestCase(C, new[] { A, B }, 1, 1, false, TestName = "Host is not a member")]
        [TestCase(A, new[] { A, A }, 1, 1, false, TestName = "Duplicate members")]
        [TestCase(A, new[] { A }, 0, 1, false, TestName = "Party id zero")]
        [TestCase(A, new[] { A }, 1, 0, false, TestName = "Revision zero")]
        public void StructuralValidity_MatchesTownPartyRulesForTheSameParty(
            string host, string[] members, int partyId, int revision, bool expected)
        {
            TownPartyNetworkEntry entry = Entry(host, members, partyId, revision);
            var profiles = new ProfileId[members.Length];
            for (int index = 0; index < members.Length; index++) profiles[index] = new ProfileId(members[index]);
            var snapshot = new TownPartySnapshot(partyId, new ProfileId(host), profiles, revision);

            Assert.That(TownPartyRules.IsValid(snapshot), Is.EqualTo(expected), "the rule's verdict");
            Assert.That(TownPartyDirectory.IsStructurallyValid(entry), Is.EqualTo(expected), "the in-place verdict");
        }

        [TestCase(0)]
        [TestCase(3)]
        public void StructuralValidity_RejectsAMemberCountOutsideOneToTwo(int memberCount)
        {
            TownPartyNetworkEntry entry = Entry(A, new[] { A, B }, 1, 1);
            entry.MemberCount = memberCount;

            Assert.That(TownPartyDirectory.IsStructurallyValid(entry), Is.False);
        }

        private static TownPartyNetworkEntry Entry(string host, string[] members, int partyId, int revision) =>
            new()
            {
                PartyId = partyId,
                Revision = revision,
                HostProfileId = host,
                FirstMemberProfileId = members.Length > 0 ? members[0] : string.Empty,
                SecondMemberProfileId = members.Length > 1 ? members[1] : string.Empty,
                MemberCount = members.Length
            };
    }
}
#endif
