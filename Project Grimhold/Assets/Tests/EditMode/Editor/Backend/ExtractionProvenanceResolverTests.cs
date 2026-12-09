#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;

namespace Tests.EditMode.Backend
{
    /// <summary>
    /// The mapping of the Raid loot origin to persistent provenance (FIX-104): Raid Dungeon, the participant's own carried units
    /// and units received from a Duo partner, plus the fail-closed fallbacks.
    /// </summary>
    public sealed class ExtractionProvenanceResolverTests
    {
        private static readonly LootId Iron = new("RES_BLACK_IRON");
        private const string Current = "raid-000900";

        private static RaidParticipantId Participant(int value)
        {
            Assert.That(RaidParticipantId.TryCreate(value, out RaidParticipantId id), Is.True);
            return id;
        }

        private static RaidLootOriginEntry Entry(RaidLootOrigin origin, int amount) => new(Iron, origin, amount);

        private static RaidLootOrigin Player(int id)
        {
            Assert.That(RaidLootOrigin.TryCreatePlayer(Participant(id), out RaidLootOrigin origin), Is.True);
            return origin;
        }

        private static AdmittedProvenanceEntry Admitted(string origin, string expedition, int amount) =>
            new(Iron, origin, expedition, amount);

        private static (string, string, int)[] Resolve(int total, RaidLootOriginEntry[] origins, AdmittedProvenanceEntry[] admitted) =>
            ExtractionProvenanceResolver.ResolveStacks(Iron, total, origins, Participant(1), admitted, Current)
                .Select(s => (s.Origin, s.ExpeditionId, s.Amount)).ToArray();

        [Test]
        public void RaidDungeonUnits_AreDungeonOfTheCurrentExpedition()
        {
            var stacks = Resolve(3, new[] { Entry(RaidLootOrigin.Dungeon, 3) }, null);

            Assert.That(stacks, Is.EqualTo(new[] { ("Dungeon", Current, 3) }));
        }

        [Test]
        public void SelfCarriedUnits_KeepTheirAdmittedProvenance()
        {
            var admitted = new[] { Admitted("Town", "", 2), Admitted("Dungeon", "raid-000101", 1) };

            var stacks = Resolve(3, new[] { Entry(Player(1), 3) }, admitted);

            Assert.That(stacks, Is.EquivalentTo(new[] { ("Town", "", 2), ("Dungeon", "raid-000101", 1) }),
                "Carried-in Dungeon units keep their admitted expedition: they are never re-stamped with the current one.");
        }

        [Test]
        public void FewerSurvivorsThanAdmitted_AreAssignedToTownFirstThenTheOldestDungeonKeys()
        {
            var admitted = new[] { Admitted("Dungeon", "raid-000101", 2), Admitted("Town", "", 2), Admitted("Dungeon", "raid-000102", 2) };

            Assert.That(Resolve(1, new[] { Entry(Player(1), 1) }, admitted), Is.EqualTo(new[] { ("Town", "", 1) }));
            Assert.That(Resolve(2, new[] { Entry(Player(1), 2) }, admitted), Is.EqualTo(new[] { ("Town", "", 2) }));
            Assert.That(Resolve(3, new[] { Entry(Player(1), 3) }, admitted),
                Is.EquivalentTo(new[] { ("Town", "", 2), ("Dungeon", "raid-000101", 1) }));
            Assert.That(Resolve(5, new[] { Entry(Player(1), 5) }, admitted),
                Is.EquivalentTo(new[] { ("Town", "", 2), ("Dungeon", "raid-000101", 2), ("Dungeon", "raid-000102", 1) }));
        }

        [Test]
        public void SelfUnitsBeyondWhatWasAdmitted_AreTown()
        {
            var admitted = new[] { Admitted("Dungeon", "raid-000101", 1) };

            var stacks = Resolve(3, new[] { Entry(Player(1), 3) }, admitted);

            Assert.That(stacks, Is.EquivalentTo(new[] { ("Town", "", 2), ("Dungeon", "raid-000101", 1) }));
        }

        [Test]
        public void UnitsReceivedFromAPartner_AreTown_EvenWhenThePartnerCarriedDungeonUnits()
        {
            var stacks = Resolve(2, new[] { Entry(Player(2), 2) }, new[] { Admitted("Dungeon", "raid-000101", 5) });

            Assert.That(stacks, Is.EqualTo(new[] { ("Town", "", 2) }));
        }

        [Test]
        public void MixedOrigins_ProduceOneStackPerProvenance()
        {
            var origins = new[] { Entry(RaidLootOrigin.Dungeon, 2), Entry(Player(1), 1), Entry(Player(2), 4) };
            var admitted = new[] { Admitted("Dungeon", "raid-000101", 1) };

            var stacks = Resolve(7, origins, admitted);

            Assert.That(stacks, Is.EquivalentTo(new[] { ("Town", "", 4), ("Dungeon", "raid-000101", 1), ("Dungeon", Current, 2) }));
            Assert.That(stacks.Sum(s => s.Item3), Is.EqualTo(7), "No unit is created or lost.");
        }

        [Test]
        public void WithoutAdmittedProvenance_CarriedUnitsAreTown_FailClosed()
        {
            // For example after a Host Migration: the replacement Host never saw the admission ticket.
            Assert.That(Resolve(2, new[] { Entry(Player(1), 2) }, null), Is.EqualTo(new[] { ("Town", "", 2) }));
            Assert.That(Resolve(2, new[] { Entry(Player(1), 2) }, new AdmittedProvenanceEntry[0]), Is.EqualTo(new[] { ("Town", "", 2) }));
        }

        [Test]
        public void UnresolvableOrigins_LabelNothingDungeon()
        {
            Assert.That(Resolve(4, null, new[] { Admitted("Dungeon", "raid-000101", 4) }), Is.EqualTo(new[] { ("Town", "", 4) }));
            Assert.That(Resolve(4, new RaidLootOriginEntry[0], null), Is.EqualTo(new[] { ("Town", "", 4) }));
        }

        [Test]
        public void OriginsLargerThanTheTotal_NeverCreateDungeonUnits()
        {
            var stacks = Resolve(2, new[] { Entry(RaidLootOrigin.Dungeon, 5) }, null);

            Assert.That(stacks.Sum(s => s.Item3), Is.EqualTo(2));
        }

        [Test]
        public void ADungeonBucketWithoutACurrentExpedition_IsNotLabeledDungeonOfAnotherRaid()
        {
            var stacks = ExtractionProvenanceResolver.ResolveStacks(Iron, 1, new[] { Entry(RaidLootOrigin.Dungeon, 1) },
                Participant(1), null, null);

            Assert.That(stacks.Single().Origin, Is.EqualTo("Dungeon"));
            Assert.That(stacks.Single().ExpeditionId, Is.Empty, "The store stamps the receipt raid id; the resolver never invents one.");
        }

        [Test]
        public void CountCarriedDungeon_FollowsTheSameAllocationAsTheExtraction()
        {
            var admitted = new[] { Admitted("Town", "", 1), Admitted("Dungeon", "raid-000101", 2), Admitted("Dungeon", "raid-000102", 3) };

            ExtractionProvenanceResolver.CountCarriedDungeon(admitted, Iron, 0, out int none, out int noneBest);
            ExtractionProvenanceResolver.CountCarriedDungeon(admitted, Iron, 1, out int town, out int townBest);
            ExtractionProvenanceResolver.CountCarriedDungeon(admitted, Iron, 4, out int some, out int someBest);
            ExtractionProvenanceResolver.CountCarriedDungeon(admitted, Iron, 99, out int all, out int allBest);

            Assert.That((none, noneBest), Is.EqualTo((0, 0)));
            Assert.That((town, townBest), Is.EqualTo((0, 0)), "The first survivor is the Town unit.");
            Assert.That((some, someBest), Is.EqualTo((3, 2)));
            Assert.That((all, allBest), Is.EqualTo((5, 3)));
        }

        // ---------------------------------------------------------------- the payload builder fails closed

        private static LootDefinitionCatalog Catalog => AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
            "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

        [Test]
        public void TryBuildItems_WithoutAResolvedSplit_LabelsNothingDungeon()
        {
            Assert.That(Catalog.TryGetIndex(Iron, out int index), Is.True);

            Assert.That(ExtractionPayloadBuilder.TryBuildItems(Catalog, new[] { index }, new[] { 3 }, new int[0], new int[0],
                out List<StashItem> items, expeditionId: "raid-000900", origin: null, aggregateDungeonAmounts: null), Is.True);

            StashItem item = items.Single();
            Assert.That(ItemProvenance.IsDungeon(item.Origin), Is.False);
            Assert.That(item.Origin, Is.EqualTo(ItemProvenance.TownToken));
            Assert.That(item.ExpeditionId, Is.Empty, "A Town unit never carries the current expedition.");
            Assert.That(item.Amount, Is.EqualTo(3));
        }

        [Test]
        public void TryBuildItems_WithProvenanceStacks_BuildsOneItemPerStack_AndKeepsTheCarriedExpedition()
        {
            Assert.That(Catalog.TryGetIndex(Iron, out int index), Is.True);
            var stacks = new[]
            {
                new[]
                {
                    new ProvenanceStack("Town", "", 2),
                    new ProvenanceStack("Dungeon", "raid-000101", 1),
                    new ProvenanceStack("Dungeon", "raid-000900", 2)
                }
            };

            Assert.That(ExtractionPayloadBuilder.TryBuildItems(Catalog, new[] { index }, new[] { 5 }, new int[0], new int[0],
                out List<StashItem> items, expeditionId: "raid-000900", aggregateProvenance: stacks), Is.True);

            Assert.That(items.Select(i => (i.Origin, i.ExpeditionId, i.Amount)), Is.EqualTo(new[]
            {
                ("Town", "", 2), ("Dungeon", "raid-000101", 1), ("Dungeon", "raid-000900", 2)
            }));
        }

        [Test]
        public void TryBuildItems_RejectsStacksThatDoNotAddUpToTheAggregate()
        {
            Assert.That(Catalog.TryGetIndex(Iron, out int index), Is.True);
            var stacks = new[] { new[] { new ProvenanceStack("Dungeon", "raid-000900", 4) } };

            Assert.That(ExtractionPayloadBuilder.TryBuildItems(Catalog, new[] { index }, new[] { 3 }, new int[0], new int[0],
                out List<StashItem> items, aggregateProvenance: stacks), Is.False);
            Assert.That(items, Is.Null);
        }
    }
}
#endif
