#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using Grimhold.Backend;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

/// <summary>
/// TASK-344 T6a-5 (S7, S8, S10, S11, S13): the extraction carries every equipment unit, plain ones included, as a staged two-word
/// record and pairs it with the commit half on the result sequence. These tests drive the shared builder and the pairing rules
/// (the same code both authorities run) from the staged arrays to the backend result body and back.
/// </summary>
public sealed class ExtractionSocketedUnitsTests
{
    private const string Fortitude = "GEM_FORTITUDE_FRAGMENT";
    private const string Swiftness = "GEM_SWIFTNESS_PERFECT";
    private const int Sequence = 7;

    private LootDefinitionCatalog _catalog;

    [SetUp]
    public void SetUp()
    {
        _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
            "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
        Assert.That(_catalog, Is.Not.Null);
    }

    private int Index(string lootId)
    {
        Assert.That(_catalog.TryGetIndex(new LootId(lootId), out int index), Is.True, lootId);
        return index;
    }

    private LootDefinition Def(string lootId)
    {
        Assert.That(_catalog.TryGet(lootId, out LootDefinition definition), Is.True, lootId);
        return definition;
    }

    // The sockets alternate Fortitude, Swiftness, empty so that a moved or lost index fails the round trip.
    private static WeaponGemSocket[] Gems(int count)
    {
        var sockets = new WeaponGemSocket[count];
        for (int i = 0; i < count; i++)
        {
            if (i % 3 == 2) continue;
            Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId(i % 3 == 0 ? Fortitude : Swiftness), out sockets[i], out string error),
                Is.True, error);
        }

        return sockets;
    }

    private EquipmentUnitNetworkData Record(string lootId, int sockets, int level)
    {
        LootDefinition definition = Def(lootId);
        if (definition.Category == LootCategory.Weapon)
        {
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, Gems(sockets), out GemSocketSet weaponSockets, out string error),
                Is.True, error);
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, definition.WeaponDefinition.NaturalScalingAttribute,
                weaponSockets, out WeaponInstanceModifiers modifiers, out error), Is.True, error);
            Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(modifiers, definition.WeaponDefinition.NaturalScalingAttribute,
                _catalog, out EquipmentUnitNetworkData weapon, out error), Is.True, error);
            return weapon;
        }

        Assert.That(GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind), Is.True);
        GemSocketSet set = default;
        if (sockets > 0) Assert.That(GemSocketSet.TryCreate(kind, Gems(sockets), out set, out string setError), Is.True, setError);
        Assert.That(EquipmentUnitNetworkData.TryCreate(kind, set, level, _catalog, out EquipmentUnitNetworkData record, out string createError),
            Is.True, createError);
        return record;
    }

    private static int[] Words(params EquipmentUnitNetworkData[] records) =>
        records.SelectMany(record => new[] { record.Word0, record.Word1 }).ToArray();

    private static readonly EquipmentSlot[] SlotOrder = ExtractionPayloadBuilder.SlotOrder;

    private static int[] NoSlots() => Enumerable.Repeat(-1, ExtractionPayloadBuilder.SlotCount).ToArray();
    private static int[] NoSlotWords() => new int[ExtractionPayloadBuilder.SlotWordCount];

    private static InventoryItemData[] ToDto(IReadOnlyList<StashItem> items) => items.Select(item => new InventoryItemData
    {
        lootId = item.LootId.Value, amount = item.Amount, instance = EquipmentInstanceData.FromInstance(item.Instance)
    }).ToArray();

    private JObject PublishBody(IReadOnlyList<StashItem> items, PreparedEquipmentLoadout prepared) => JObject.Parse(
        InventoryRequestJson.Encode(new PublishExtractionResultRequest
        {
            raidId = "raid", resultId = "raid:profile:1", resultSequence = Sequence, targetCharacterId = "profile",
            items = ToDto(items), preparedEquipment = PreparedEquipmentData.FromLoadout(prepared),
            experienceGranted = 0, issuedAt = "now", hostSignature = ""
        }));

    /// <summary>The backend result body of one unit, parsed back into a record the way the Raid admission reads it.</summary>
    private EquipmentUnitNetworkData ReadBack(string lootId, JToken modifiers)
    {
        LootDefinition definition = Def(lootId);
        if (modifiers == null || modifiers.Type == JTokenType.Null) return default;
        var data = new EquipmentInstanceData
        {
            modifiers = JsonConvert.DeserializeObject<WeaponInstanceModifiersData>(modifiers.ToString(Formatting.None))
        };
        Assert.That(data.TryToInstance(definition, false, out EquipmentInstance instance, out string error, _catalog,
            requireGemIdentity: false, pieceSockets: true), Is.True, error);
        if (definition.Category == LootCategory.Weapon)
        {
            Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(instance.Modifiers.Value, definition.WeaponDefinition.NaturalScalingAttribute,
                _catalog, out EquipmentUnitNetworkData weapon, out error), Is.True, error);
            return weapon;
        }

        Assert.That(GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind), Is.True);
        Assert.That(EquipmentUnitNetworkData.TryCreate(kind, instance.GemSockets, instance.ArmorUpgradeLevel, _catalog,
            out EquipmentUnitNetworkData record, out error), Is.True, error);
        return record;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Every piece kind: staged record -> items and prepared slots -> backend result body -> record.

    private static readonly object[] PieceCases =
    {
        new object[] { "arming_sword", 4, 0 },
        new object[] { "arming_sword", 3, 0 },
        new object[] { "placeholder_armor", 5, 2 },
        new object[] { "placeholder_armor", 0, 1 },
        new object[] { "shield", 3, 0 },
        new object[] { "shield", 1, 0 },
        new object[] { "placeholder_gloves", 2, 1 },
        new object[] { "placeholder_helmet", 1, 0 },
        new object[] { "placeholder_helmet", 0, 3 },
        new object[] { "placeholder_boots", 2, 3 },
    };

    [TestCaseSource(nameof(PieceCases))]
    public void EveryPieceKind_AsABackpackUnit_GoesToTheResultBodyAndBack(string lootId, int sockets, int level)
    {
        EquipmentUnitNetworkData record = Record(lootId, sockets, level);
        Assert.That(record.IsEmpty, Is.False);

        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog, new int[0], new int[0], new[] { Index(lootId) }, Words(record),
            out List<StashItem> items), Is.True);
        Assert.That(items, Has.Count.EqualTo(1));
        Assert.That(items[0].Amount, Is.EqualTo(1));
        Assert.That(items[0].Instance.HasIdentity, Is.False, "The result is ID-free.");

        Assert.That(ExtractionPayloadBuilder.TryBuildPrepared(_catalog, NoSlots(), NoSlotWords(), out PreparedEquipmentLoadout none), Is.True);
        JObject entry = (JObject)PublishBody(items, none)["items"][0];

        Assert.That(entry["lootId"].Value<string>(), Is.EqualTo(lootId));
        Assert.That(entry["amount"].Value<int>(), Is.EqualTo(1));
        AssertCanonicalModifiers(lootId, sockets, level, entry["modifiers"]);
        Assert.That(ReadBack(lootId, entry["modifiers"]), Is.EqualTo(record), "The body decodes to the same record.");
    }

    [TestCaseSource(nameof(PieceCases))]
    public void EveryPieceKind_InAnEquipmentSlot_GoesToTheResultBodyAndBack(string lootId, int sockets, int level)
    {
        EquipmentUnitNetworkData record = Record(lootId, sockets, level);
        LootDefinition definition = Def(lootId);
        EquipmentSlot slot = definition.Category switch
        {
            LootCategory.Weapon => EquipmentSlot.WeaponSetAMainHand,
            LootCategory.Shield => EquipmentSlot.WeaponSetAOffHand,
            LootCategory.Helmet => EquipmentSlot.Helmet,
            LootCategory.Armor => EquipmentSlot.Armor,
            LootCategory.Gloves => EquipmentSlot.Gloves,
            _ => EquipmentSlot.Boots
        };
        int position = System.Array.IndexOf(SlotOrder, slot);
        int[] slotIndices = NoSlots();
        int[] slotWords = NoSlotWords();
        slotIndices[position] = Index(lootId);
        slotWords[2 * position] = record.Word0;
        slotWords[2 * position + 1] = record.Word1;

        Assert.That(ExtractionPayloadBuilder.TryBuildPrepared(_catalog, slotIndices, slotWords, out PreparedEquipmentLoadout prepared), Is.True);
        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog, new int[0], new int[0], new int[0], new int[0], out List<StashItem> items), Is.True);
        JToken body = PublishBody(items, prepared)["preparedEquipment"];
        JToken json = body[PreparedEquipmentJsonConverter.Name(slot)];

        Assert.That(json["lootId"].Value<string>(), Is.EqualTo(lootId));
        AssertCanonicalModifiers(lootId, sockets, level, json["modifiers"]);
        Assert.That(ReadBack(lootId, json["modifiers"]), Is.EqualTo(record));
        Assert.That(body.Children<JProperty>().Count(property => property.Value.Type != JTokenType.Null), Is.EqualTo(1),
            "No other slot is touched.");
    }

    /// <summary>The canonical forms of ItemInstanceArchitecture section 4.8 (Raid result shape).</summary>
    private void AssertCanonicalModifiers(string lootId, int sockets, int level, JToken modifiers)
    {
        LootCategory category = Def(lootId).Category;
        if (category == LootCategory.Weapon)
        {
            Assert.That(modifiers["gemSocketCount"].Value<int>(), Is.EqualTo(sockets));
            Assert.That(modifiers["upgradeLevel"], Is.Null);
        }
        else if (category == LootCategory.Shield)
        {
            Assert.That(modifiers["upgradeLevel"], Is.Null, "A shield has no level.");
            Assert.That(modifiers["gemSocketCount"].Value<int>(), Is.EqualTo(sockets));
        }
        else if (sockets == 0)
        {
            Assert.That(((JObject)modifiers).Properties().Select(property => property.Name), Is.EqualTo(new[] { "upgradeLevel" }),
                "A leveled piece without sockets is the section 4.4 form, valid below schema 5.");
            Assert.That(modifiers["upgradeLevel"].Value<int>(), Is.EqualTo(level));
        }
        else
        {
            Assert.That(modifiers["upgradeLevel"].Value<int>(), Is.EqualTo(level));
            Assert.That(modifiers["gemSocketCount"].Value<int>(), Is.EqualTo(sockets));
        }

        if (sockets == 0) return;
        var gems = (JArray)modifiers["gems"];
        Assert.That(gems, Has.Count.EqualTo(sockets));
        for (int i = 0; i < sockets; i++)
        {
            string expected = i % 3 == 0 ? Fortitude : i % 3 == 1 ? Swiftness : null;
            Assert.That(gems[i].Type, Is.EqualTo(expected == null ? JTokenType.Null : JTokenType.String), $"socket {i}");
            if (expected != null) Assert.That(gems[i].Value<string>(), Is.EqualTo(expected), $"socket {i}");
        }
    }

    [Test]
    public void ALeveledPieceWithNoSockets_AndAPlainPiece_KeepTheirPreviousBodies()
    {
        int[] indices = { Index("placeholder_armor"), Index("placeholder_boots") };
        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog, new int[0], new int[0], indices,
            Words(Record("placeholder_armor", 0, 2), default), out List<StashItem> items), Is.True);
        Assert.That(ExtractionPayloadBuilder.TryBuildPrepared(_catalog, NoSlots(), NoSlotWords(), out PreparedEquipmentLoadout none), Is.True);

        JArray body = (JArray)PublishBody(items, none)["items"];

        Assert.That(body[0]["modifiers"].ToString(Formatting.None), Is.EqualTo("{\"upgradeLevel\":2}"));
        Assert.That(body[1]["modifiers"], Is.Null, "A plain unit has no modifiers, exactly as before.");
        Assert.That(items[1].Instance, Is.Null);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // S13 and S10: equipment is never an aggregate, plain pieces extract as before.

    [Test]
    public void IdenticalPlainPieces_AreOneUnitEach_AndNeverMerge()
    {
        int boots = Index("placeholder_boots");
        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog, new int[0], new int[0], new[] { boots, boots, boots }, new int[6],
            out List<StashItem> items), Is.True);

        Assert.That(items.Select(item => (item.LootId.Value, item.Amount, item.Instance == null)),
            Is.EqualTo(Enumerable.Repeat(("placeholder_boots", 1, true), 3)));
    }

    [Test]
    public void NonEquipmentKeepsItsStack_AndSitsBesideTheUnits()
    {
        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog, new[] { Index("RES_WITHERED_BONE") }, new[] { 4 },
            new[] { Index("arming_sword") }, new int[2], out List<StashItem> items), Is.True);

        Assert.That(items.Count, Is.EqualTo(2));
        StashItem bone = items.Single(item => item.LootId.Value == "RES_WITHERED_BONE");
        Assert.That(bone.Amount, Is.EqualTo(4));
        Assert.That(items.Single(item => item.LootId.Value == "arming_sword").Amount, Is.EqualTo(1));
    }

    [Test]
    public void AnEquipmentTemplateInTheAggregate_IsRejected_BecauseNoEquipmentStacks()
    {
        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog, new[] { Index("arming_sword") }, new[] { 2 },
            new int[0], new int[0], out _), Is.False);
        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog, new[] { Index("placeholder_boots") }, new[] { 1 },
            new int[0], new int[0], out _), Is.False);
    }

    [Test]
    public void ANonEquipmentTemplateAsAUnit_IsRejected()
    {
        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog, new int[0], new int[0], new[] { Index("RES_WITHERED_BONE") }, new int[2], out _), Is.False);
    }

    // Weapons with 0-2 sockets keep their previous bodies: the old one-word carrier widens to the record, and the unit built
    // from the record carries exactly the modifiers that the previous builder produced.
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    public void WeaponsWithZeroToTwoSockets_ExtractExactlyAsBefore(int sockets)
    {
        LootDefinition sword = Def("arming_sword");
        CharacterAttribute natural = sword.WeaponDefinition.NaturalScalingAttribute;
        Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, Gems(sockets), out GemSocketSet set, out string error), Is.True, error);
        Assert.That(WeaponScalingModifier.TryCreate(natural, WeaponScalingGrade.C, out WeaponScalingModifier scaling, out error), Is.True, error);
        Assert.That(WeaponInstanceModifiers.TryCreate(scaling, default, natural, set, out WeaponInstanceModifiers modifiers, out error),
            Is.True, error);
        Assert.That(WeaponInstanceModifiersNetworkData.TryCreate(modifiers, natural, _catalog, out WeaponInstanceModifiersNetworkData oldWord,
            out error), Is.True, error);
        Assert.That(oldWord.TryWiden(out EquipmentUnitNetworkData record, out error), Is.True, error);

        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog, new int[0], new int[0], new[] { Index("arming_sword") }, Words(record),
            out List<StashItem> items), Is.True);
        Assert.That(ExtractionPayloadBuilder.TryBuildPrepared(_catalog, NoSlots(), NoSlotWords(), out PreparedEquipmentLoadout none), Is.True);

        Assert.That(items[0].Instance.Modifiers, Is.EqualTo(modifiers.Normalize()));
        Assert.That(items[0].Instance.GemSockets.Count, Is.Zero);
        JToken body = PublishBody(items, none)["items"][0]["modifiers"];
        Assert.That(body["gemSocketCount"].Value<int>(), Is.EqualTo(sockets), "A weapon keeps gemSocketCount, zero included.");
        Assert.That(body["primary"]["grade"].Value<string>(), Is.EqualTo("C"));
        Assert.That(body["upgradeLevel"], Is.Null);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Pairing: both halves, same sequence, no ordering assumption, nothing built unless both agree.

    private (ExtractionPayloadBuilder.StagedHalf stage, ExtractionPayloadBuilder.CommitHalf commit) ValidPair(int sequence = Sequence)
    {
        int[] unitIndices = { Index("arming_sword"), Index("placeholder_boots"), Index("shield") };
        int[] unitWords = Words(Record("arming_sword", 4, 0), default, Record("shield", 2, 0));
        int[] slotIndices = NoSlots();
        int[] slotWords = NoSlotWords();
        int armor = System.Array.IndexOf(SlotOrder, EquipmentSlot.Armor);
        EquipmentUnitNetworkData chest = Record("placeholder_armor", 5, 2);
        slotIndices[armor] = Index("placeholder_armor");
        slotWords[2 * armor] = chest.Word0;
        slotWords[2 * armor + 1] = chest.Word1;
        var stage = new ExtractionPayloadBuilder.StagedHalf(sequence, unitIndices, unitWords, slotWords);
        var commit = new ExtractionPayloadBuilder.CommitHalf(sequence, new[] { Index("RES_WITHERED_BONE") }, new[] { 5 }, slotIndices,
            unitIndices.Length, ExtractionPayloadBuilder.ComputeDigest(sequence, unitIndices, unitWords, slotIndices, slotWords));
        return (stage, commit);
    }

    private ExtractionPayloadBuilder.PairOutcome Pair(ExtractionPayloadBuilder.StagedHalf? stage, ExtractionPayloadBuilder.CommitHalf? commit,
        out List<StashItem> items, out PreparedEquipmentLoadout prepared, out string error) =>
        ExtractionPayloadBuilder.TryPair(stage, commit, _catalog, out items, out prepared, out error);

    [Test]
    public void ACompletePair_BuildsEveryUnitAndEverySlot()
    {
        var (stage, commit) = ValidPair();

        Assert.That(Pair(stage, commit, out List<StashItem> items, out PreparedEquipmentLoadout prepared, out string error),
            Is.EqualTo(ExtractionPayloadBuilder.PairOutcome.Paired), error);

        Assert.That(items.Select(item => item.LootId.Value), Is.EquivalentTo(new[] { "arming_sword", "placeholder_boots", "shield", "RES_WITHERED_BONE" }));
        Assert.That(items.Single(item => item.LootId.Value == "arming_sword").Instance.GemSocketCount, Is.EqualTo(4));
        Assert.That(items.Single(item => item.LootId.Value == "shield").Instance.GemSocketCount, Is.EqualTo(2));
        Assert.That(items.Single(item => item.LootId.Value == "RES_WITHERED_BONE").Amount, Is.EqualTo(5));
        EquipmentInstance chest = prepared.GetInstance(EquipmentSlot.Armor);
        Assert.That(chest.GemSocketCount, Is.EqualTo(5));
        Assert.That(chest.ArmorUpgradeLevel, Is.EqualTo(2));
    }

    [Test]
    public void TheOrderOfArrival_IsNotAssumed_EitherHalfAloneWaits()
    {
        var (stage, commit) = ValidPair();

        Assert.That(Pair(null, commit, out List<StashItem> noStageItems, out _, out string noStage),
            Is.EqualTo(ExtractionPayloadBuilder.PairOutcome.Incomplete));
        Assert.That(noStage, Does.Contain("stage"), "A missing stage is named, never silently ignored.");
        Assert.That(noStageItems, Is.Null.Or.Empty, "Nothing is built from a lone commit half.");
        Assert.That(Pair(stage, null, out List<StashItem> noCommitItems, out _, out string noCommit),
            Is.EqualTo(ExtractionPayloadBuilder.PairOutcome.Incomplete));
        Assert.That(noCommit, Does.Contain("commit"));
        Assert.That(noCommitItems, Is.Null.Or.Empty);
    }

    [Test]
    public void AStageAndACommitForDifferentSequences_AreRejected()
    {
        var (stage, _) = ValidPair(Sequence);
        var (_, otherCommit) = ValidPair(Sequence + 1);

        Assert.That(Pair(stage, otherCommit, out List<StashItem> items, out _, out string error),
            Is.EqualTo(ExtractionPayloadBuilder.PairOutcome.Rejected));
        Assert.That(error, Does.Contain("sequence"));
        Assert.That(items, Is.Null.Or.Empty);
    }

    [Test]
    public void ACountMismatch_IsRejected_WithNothingBuilt()
    {
        var (stage, commit) = ValidPair();
        var wrong = new ExtractionPayloadBuilder.CommitHalf(Sequence, commit.AggregateIndices, commit.AggregateAmounts, commit.SlotIndices,
            commit.StagedUnitCount + 1, commit.StagedDigest);

        Assert.That(Pair(stage, wrong, out List<StashItem> items, out PreparedEquipmentLoadout prepared, out string error),
            Is.EqualTo(ExtractionPayloadBuilder.PairOutcome.Rejected));
        Assert.That(error, Does.Contain("count"));
        Assert.That(items, Is.Null.Or.Empty);
        Assert.That(prepared.HasAnyEquipment, Is.False);
    }

    [Test]
    public void ADigestMismatch_IsRejected_ForEveryStagedArray()
    {
        var (stage, commit) = ValidPair();
        int[][] mutated =
        {
            (int[])stage.UnitIndices.Clone(), (int[])stage.UnitWords.Clone(), (int[])stage.SlotWords.Clone(), (int[])commit.SlotIndices.Clone()
        };
        mutated[0][1] = Index("placeholder_gloves");
        mutated[1][3] ^= 1;
        mutated[2][ExtractionPayloadBuilder.SlotWordCount - 1] ^= 1;
        mutated[3][0] = Index("arming_sword");

        var mutations = new[]
        {
            (new ExtractionPayloadBuilder.StagedHalf(Sequence, mutated[0], stage.UnitWords, stage.SlotWords), commit),
            (new ExtractionPayloadBuilder.StagedHalf(Sequence, stage.UnitIndices, mutated[1], stage.SlotWords), commit),
            (new ExtractionPayloadBuilder.StagedHalf(Sequence, stage.UnitIndices, stage.UnitWords, mutated[2]), commit),
            (stage, new ExtractionPayloadBuilder.CommitHalf(Sequence, commit.AggregateIndices, commit.AggregateAmounts, mutated[3],
                commit.StagedUnitCount, commit.StagedDigest))
        };

        for (int i = 0; i < mutations.Length; i++)
        {
            Assert.That(Pair(mutations[i].Item1, mutations[i].Item2, out List<StashItem> items, out _, out string error),
                Is.EqualTo(ExtractionPayloadBuilder.PairOutcome.Rejected), $"mutation {i}");
            Assert.That(error, Does.Contain("digest"), $"mutation {i}");
            Assert.That(items, Is.Null.Or.Empty);
        }
    }

    [Test]
    public void ARecordThatDoesNotDecodeForItsTemplate_IsRejected_NeverTruncated()
    {
        var (stage, commit) = ValidPair();
        // Two sockets are a legal record for gloves, but a helmet holds one: the unit must fail, not lose a socket.
        EquipmentUnitNetworkData tooMany = Record("placeholder_gloves", 2, 0);
        int[] indices = (int[])stage.UnitIndices.Clone();
        int[] words = (int[])stage.UnitWords.Clone();
        indices[1] = Index("placeholder_helmet");
        words[2] = tooMany.Word0;
        words[3] = tooMany.Word1;
        var badStage = new ExtractionPayloadBuilder.StagedHalf(Sequence, indices, words, stage.SlotWords);
        var badCommit = new ExtractionPayloadBuilder.CommitHalf(Sequence, commit.AggregateIndices, commit.AggregateAmounts, commit.SlotIndices,
            indices.Length, ExtractionPayloadBuilder.ComputeDigest(Sequence, indices, words, commit.SlotIndices, stage.SlotWords));

        Assert.That(Pair(badStage, badCommit, out List<StashItem> items, out _, out string error),
            Is.EqualTo(ExtractionPayloadBuilder.PairOutcome.Rejected));
        Assert.That(error, Is.Not.Empty);
        Assert.That(items, Is.Null.Or.Empty, "No partial commit.");
    }

    [Test]
    public void ANonZeroRecordForAnEmptySlot_IsRejected()
    {
        var (stage, commit) = ValidPair();
        int[] slotWords = (int[])stage.SlotWords.Clone();
        slotWords[0] = 1;
        var badStage = new ExtractionPayloadBuilder.StagedHalf(Sequence, stage.UnitIndices, stage.UnitWords, slotWords);
        var badCommit = new ExtractionPayloadBuilder.CommitHalf(Sequence, commit.AggregateIndices, commit.AggregateAmounts, commit.SlotIndices,
            commit.StagedUnitCount, ExtractionPayloadBuilder.ComputeDigest(Sequence, stage.UnitIndices, stage.UnitWords, commit.SlotIndices, slotWords));

        Assert.That(Pair(badStage, badCommit, out _, out _, out string error), Is.EqualTo(ExtractionPayloadBuilder.PairOutcome.Rejected));
        Assert.That(error, Does.Contain("slot"));
    }

    [Test]
    public void AnEquipmentTemplateInTheCommitAggregates_IsRejected()
    {
        var (stage, commit) = ValidPair();
        var bad = new ExtractionPayloadBuilder.CommitHalf(Sequence, new[] { Index("RES_WITHERED_BONE"), Index("placeholder_boots") }, new[] { 1, 2 },
            commit.SlotIndices, commit.StagedUnitCount, commit.StagedDigest);

        Assert.That(Pair(stage, bad, out List<StashItem> items, out _, out string error), Is.EqualTo(ExtractionPayloadBuilder.PairOutcome.Rejected));
        Assert.That(error, Is.Not.Empty);
        Assert.That(items, Is.Null.Or.Empty);
    }

    [Test]
    public void TheBounds_FollowTheSlotCounts_AndOneMoreIsRejected()
    {
        int units = ExtractionPayloadBuilder.MaxStagedUnits;
        Assert.That(units, Is.EqualTo(PlayerLootReceiver.PhysicalSlotCount));
        int sword = Index("arming_sword");
        int[] indices = Enumerable.Repeat(sword, units).ToArray();
        int[] words = new int[2 * units];
        int[] slotIndices = NoSlots();
        int[] slotWords = NoSlotWords();
        var full = new ExtractionPayloadBuilder.StagedHalf(Sequence, indices, words, slotWords);
        var fullCommit = new ExtractionPayloadBuilder.CommitHalf(Sequence, new int[0], new int[0], slotIndices, units,
            ExtractionPayloadBuilder.ComputeDigest(Sequence, indices, words, slotIndices, slotWords));
        Assert.That(Pair(full, fullCommit, out _, out _, out string error), Is.EqualTo(ExtractionPayloadBuilder.PairOutcome.Paired), error);

        int[] over = indices.Concat(new[] { sword }).ToArray();
        int[] overWords = new int[2 * over.Length];
        var tooMany = new ExtractionPayloadBuilder.StagedHalf(Sequence, over, overWords, slotWords);
        var tooManyCommit = new ExtractionPayloadBuilder.CommitHalf(Sequence, new int[0], new int[0], slotIndices, over.Length,
            ExtractionPayloadBuilder.ComputeDigest(Sequence, over, overWords, slotIndices, slotWords));
        Assert.That(Pair(tooMany, tooManyCommit, out _, out _, out _), Is.EqualTo(ExtractionPayloadBuilder.PairOutcome.Rejected));

        // Units and non-equipment types share the thirty backpack slots.
        var sharedCommit = new ExtractionPayloadBuilder.CommitHalf(Sequence, new[] { Index("RES_WITHERED_BONE") }, new[] { 1 }, slotIndices, units,
            ExtractionPayloadBuilder.ComputeDigest(Sequence, indices, words, slotIndices, slotWords));
        Assert.That(Pair(full, sharedCommit, out _, out _, out _), Is.EqualTo(ExtractionPayloadBuilder.PairOutcome.Rejected));

        var wrongWords = new ExtractionPayloadBuilder.StagedHalf(Sequence, indices, new int[units], slotWords);
        Assert.That(Pair(wrongWords, fullCommit, out _, out _, out _), Is.EqualTo(ExtractionPayloadBuilder.PairOutcome.Rejected));
        var wrongSlots = new ExtractionPayloadBuilder.StagedHalf(Sequence, indices, words, new int[ExtractionPayloadBuilder.SlotWordCount - 1]);
        Assert.That(Pair(wrongSlots, fullCommit, out _, out _, out _), Is.EqualTo(ExtractionPayloadBuilder.PairOutcome.Rejected));
    }

    [Test]
    public void TheDigest_DependsOnTheSequenceAndOnEveryWord()
    {
        var (stage, commit) = ValidPair();
        int baseline = commit.StagedDigest;

        Assert.That(ExtractionPayloadBuilder.ComputeDigest(Sequence + 1, stage.UnitIndices, stage.UnitWords, commit.SlotIndices, stage.SlotWords),
            Is.Not.EqualTo(baseline));
        for (int word = 0; word < stage.UnitWords.Length; word++)
        {
            int[] changed = (int[])stage.UnitWords.Clone();
            changed[word] ^= 1 << 5;
            Assert.That(ExtractionPayloadBuilder.ComputeDigest(Sequence, stage.UnitIndices, changed, commit.SlotIndices, stage.SlotWords),
                Is.Not.EqualTo(baseline), $"unit word {word}");
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Owner below inventory schema 5 (decision recorded in ExtractionArchitecture.md "T6a-5 as built").

    private (List<StashItem> items, PreparedEquipmentLoadout prepared) Build(string lootId, int sockets, int level, bool inSlot)
    {
        EquipmentUnitNetworkData record = Record(lootId, sockets, level);
        int[] slotIndices = NoSlots();
        int[] slotWords = NoSlotWords();
        int[] unitIndices = new int[0];
        int[] unitWords = new int[0];
        if (inSlot)
        {
            int position = System.Array.IndexOf(SlotOrder, EquipmentSlot.Armor);
            slotIndices[position] = Index(lootId);
            slotWords[2 * position] = record.Word0;
            slotWords[2 * position + 1] = record.Word1;
        }
        else
        {
            unitIndices = new[] { Index(lootId) };
            unitWords = Words(record);
        }

        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog, new int[0], new int[0], unitIndices, unitWords, out List<StashItem> items), Is.True);
        Assert.That(ExtractionPayloadBuilder.TryBuildPrepared(_catalog, slotIndices, slotWords, out PreparedEquipmentLoadout prepared), Is.True);
        return (items, prepared);
    }

    [TestCase("shield", 1, 0, false)]
    [TestCase("placeholder_armor", 1, 0, false)]
    [TestCase("placeholder_armor", 5, 2, true)]
    [TestCase("arming_sword", 3, 0, false)]
    [TestCase("arming_sword", 4, 0, false)]
    public void AnOwnerBelowSchemaFive_RejectsASocketedNonWeapon_AndAWeaponWithMoreThanTwoSockets(string lootId, int sockets, int level, bool inSlot)
    {
        var (items, prepared) = Build(lootId, sockets, level, inSlot);

        foreach (int schema in new[] { 3, 4 })
        {
            Assert.That(ExtractionPayloadBuilder.TryRequireOwnerSchema(items, prepared, schema, out string error), Is.False, $"schema {schema}");
            Assert.That(error, Does.Contain("schema"));
        }

        Assert.That(ExtractionPayloadBuilder.TryRequireOwnerSchema(items, prepared, 5, out string ok), Is.True, ok);
    }

    [TestCase("placeholder_armor", 0, 3, false)]
    [TestCase("placeholder_armor", 0, 2, true)]
    [TestCase("arming_sword", 0, 0, false)]
    [TestCase("arming_sword", 2, 0, false)]
    public void AnOwnerBelowSchemaFive_StillExtractsTheOldForms(string lootId, int sockets, int level, bool inSlot)
    {
        var (items, prepared) = Build(lootId, sockets, level, inSlot);

        foreach (int schema in new[] { 3, 4, 5 })
            Assert.That(ExtractionPayloadBuilder.TryRequireOwnerSchema(items, prepared, schema, out string error), Is.True, $"schema {schema}: {error}");
    }
}
#endif
