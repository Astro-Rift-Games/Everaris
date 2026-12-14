#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.IO;
using Grimhold.Backend;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Stash
{
    /// <summary>
    /// Parity tests locking C# domain rules and wire DTOs (US-102 / TASK-383) to the shared
    /// backend fixture at <c>backend/tests/fixtures/loot-traceability-wire-contract.json</c>.
    /// </summary>
    public sealed class LootTraceabilityWireContractTests
    {
        private static JObject LoadFixture()
        {
            string path = Path.GetFullPath(Path.Combine(
                Application.dataPath, "..", "..", "backend", "tests", "fixtures", "loot-traceability-wire-contract.json"));
            Assert.That(File.Exists(path), Is.True, $"Missing shared wire fixture at '{path}'.");
            return JObject.Parse(File.ReadAllText(path));
        }

        [Test]
        public void SchemaAndProtocolConstants_MatchSharedFixture()
        {
            JObject fixture = LoadFixture();
            Assert.That(ItemProvenance.TraceabilitySchemaVersion, Is.EqualTo((int)fixture["schema"]));
            Assert.That(InventoryProtocol.Version, Is.EqualTo(((int)fixture["protocol"]).ToString()));
        }

        [Test]
        public void ValidAndInvalidTraceabilities_MatchSharedFixtureRules()
        {
            JObject fixture = LoadFixture();

            foreach (JObject entry in (JArray)fixture["validTraceabilities"])
            {
                string name = (string)entry["name"];
                var dto = entry["value"].ToObject<LootTraceabilityData>();
                Assert.That(dto, Is.Not.Null, name);
                Assert.That(dto.TryToTraceability(out LootTraceability parsed, out string error), Is.True, $"{name}: {error}");
                Assert.That(parsed.IsValidWire, Is.True, name);

                LootTraceabilityData roundTrip = LootTraceabilityData.FromTraceability(parsed);
                string reserialized = JsonConvert.SerializeObject(roundTrip, Formatting.None);
                var reparsed = JsonConvert.DeserializeObject<LootTraceabilityData>(reserialized);
                Assert.That(reparsed.TryToTraceability(out LootTraceability second, out _), Is.True, name);
                Assert.That(second, Is.EqualTo(parsed), name);
            }

            foreach (JObject entry in (JArray)fixture["invalidTraceabilities"])
            {
                string name = (string)entry["name"];
                var dto = entry["value"].ToObject<LootTraceabilityData>();
                Assert.That(dto.TryToTraceability(out _, out _), Is.False, $"Expected '{name}' to be rejected.");
            }
        }

        [Test]
        public void PrioritySplitAndMergeCases_MatchSharedFixtureVectors()
        {
            JObject fixture = LoadFixture();

            foreach (JObject testCase in (JArray)fixture["prioritySplitCases"])
            {
                string name = (string)testCase["name"];
                int takeAmount = (int)testCase["takeAmount"];
                LootTraceabilityLot[] input = ParseLots((JArray)testCase["inputLots"]);
                LootTraceabilityLot[] expectedTaken = ParseLots((JArray)testCase["expectedTaken"]);
                LootTraceabilityLot[] expectedRemaining = ParseLots((JArray)testCase["expectedRemaining"]);

                Assert.That(LootTraceabilityLotRules.TryTakeByPriority(input, takeAmount, out var taken, out var remaining),
                    Is.True, name);
                Assert.That(taken, Is.EqualTo(expectedTaken), name + " (taken)");
                Assert.That(remaining, Is.EqualTo(expectedRemaining), name + " (remaining)");
            }

            foreach (JObject testCase in (JArray)fixture["mergeCases"])
            {
                string name = (string)testCase["name"];
                LootTraceabilityLot[] target = ParseLots((JArray)testCase["targetLots"]);
                LootTraceabilityLot[] incoming = ParseLots((JArray)testCase["incomingLots"]);
                LootTraceabilityLot[] expectedMerged = ParseLots((JArray)testCase["expectedMerged"]);

                LootTraceabilityLot[] merged = LootTraceabilityLotRules.Merge(target, incoming);
                Assert.That(merged, Is.EqualTo(expectedMerged), name);
            }
        }

        [Test]
        public void OptionAMigrationCases_MatchSharedFixtureVectors()
        {
            JObject fixture = LoadFixture();

            foreach (JObject testCase in (JArray)fixture["optionAMigrationCases"])
            {
                string name = (string)testCase["name"];
                string kind = (string)testCase["kind"];
                JObject input = (JObject)testCase["input"];

                if (kind == "stackable")
                {
                    int amount = (int)input["amount"];
                    string origin = (string)input["origin"];
                    string expeditionId = (string)input["expeditionId"];
                    LootTraceabilityLot[] expected = ParseLots((JArray)testCase["expected"]);

                    LootTraceabilityLot[] migrated = LootTraceabilityLotRules.LegacyFromV7Provenance(amount, origin, expeditionId);
                    Assert.That(migrated, Is.EqualTo(expected), name);
                }
                else if (kind == "gem")
                {
                    string origin = (string)input["origin"];
                    var expectedDto = testCase["expected"].ToObject<LootTraceabilityData>();
                    Assert.That(expectedDto.TryToTraceability(out LootTraceability expected, out _), Is.True, name);
                    Assert.That(LootTraceability.LegacyGem(origin), Is.EqualTo(expected), name);
                }
                else if (kind == "equipment")
                {
                    var expectedDto = testCase["expected"].ToObject<LootTraceabilityData>();
                    Assert.That(expectedDto.TryToTraceability(out LootTraceability expected, out _), Is.True, name);
                    Assert.That(LootTraceability.LegacyEquipment(), Is.EqualTo(expected), name);
                }
                else
                {
                    Assert.Fail($"Unknown migration kind '{kind}'.");
                }
            }
        }

        private static LootTraceabilityLot[] ParseLots(JArray array)
        {
            var result = new LootTraceabilityLot[array.Count];
            for (int i = 0; i < array.Count; i++)
            {
                var dto = array[i].ToObject<LootTraceabilityLotData>();
                Assert.That(dto.TryToLot(out LootTraceabilityLot lot, out string error), Is.True, error);
                result[i] = lot;
            }
            return result;
        }
    }
}
#endif
