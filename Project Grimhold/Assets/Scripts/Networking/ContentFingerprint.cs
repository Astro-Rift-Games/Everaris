using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

/// <summary>
/// Short, deterministic fingerprint of the content catalogs whose ids are mapped to network indices
/// (loot, abilities and missions). Two builds produce the same fingerprint only when every catalog
/// enumerates the same ids in the same index order, so a Photon AppVersion derived from it keeps
/// builds with different catalogs in separate Photon worlds. See SessionLifecycleAndSpawning.md,
/// "Build/content segregation".
/// </summary>
/// <remarks>
/// The hashed byte stream is UTF-8 text: a version line, then per section
/// <c>name:count\n</c> followed by <c>utf8ByteLength:id\n</c> for each id. Section markers make a
/// move between catalogs change the result and the length prefixes keep id boundaries unambiguous.
/// Lists are hashed in the order given: callers pass each catalog's own ordinal-sorted enumeration,
/// so the fingerprint follows the index-to-id mapping instead of re-implementing the sort rule.
/// </remarks>
public static class ContentFingerprint
{
    public const int HexLength = 16;

    private const string FormatLine = "grimhold-content-fingerprint/v1";
    private const string HexDigits = "0123456789abcdef";

    /// <summary>Fingerprints the three catalogs through their own sorted, deduplicated id enumeration.</summary>
    public static string Compute(
        LootDefinitionCatalog lootCatalog,
        AbilityDefinitionCatalog abilityCatalog,
        MissionDefinitionCatalog missionCatalog)
    {
        if (lootCatalog == null) throw new ArgumentNullException(nameof(lootCatalog));
        if (abilityCatalog == null) throw new ArgumentNullException(nameof(abilityCatalog));
        if (missionCatalog == null) throw new ArgumentNullException(nameof(missionCatalog));

        var lootIds = new List<string>(lootCatalog.DefinitionCount);
        for (int index = 0; index < lootCatalog.DefinitionCount; index++)
        {
            if (!lootCatalog.TryGetByIndex(index, out LootDefinition definition))
            {
                throw new InvalidOperationException($"Loot catalog '{lootCatalog.name}' has no definition at index {index}.");
            }

            lootIds.Add(definition.Id);
        }

        IReadOnlyList<MissionDefinition> missions = missionCatalog.Definitions;
        var missionIds = new List<string>(missions.Count);
        for (int index = 0; index < missions.Count; index++)
        {
            missionIds.Add(missions[index].Id);
        }

        return Compute(lootIds, abilityCatalog.GetSortedIds(), missionIds);
    }

    /// <summary>
    /// Fingerprints id lists that are already in catalog index order. The order is part of the input.
    /// </summary>
    public static string Compute(
        IReadOnlyList<string> lootIds,
        IReadOnlyList<string> abilityIds,
        IReadOnlyList<string> missionIds)
    {
        if (lootIds == null) throw new ArgumentNullException(nameof(lootIds));
        if (abilityIds == null) throw new ArgumentNullException(nameof(abilityIds));
        if (missionIds == null) throw new ArgumentNullException(nameof(missionIds));

        var content = new StringBuilder(FormatLine).Append('\n');
        AppendSection(content, "loot", lootIds);
        AppendSection(content, "abilities", abilityIds);
        AppendSection(content, "missions", missionIds);

        using SHA256 sha256 = SHA256.Create();
        byte[] hash = sha256.ComputeHash(Encoding.UTF8.GetBytes(content.ToString()));

        var hex = new StringBuilder(HexLength);
        for (int index = 0; index < HexLength / 2; index++)
        {
            hex.Append(HexDigits[hash[index] >> 4]).Append(HexDigits[hash[index] & 0xF]);
        }

        return hex.ToString();
    }

    private static void AppendSection(StringBuilder content, string name, IReadOnlyList<string> ids)
    {
        content.Append(name).Append(':').Append(ids.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
        for (int index = 0; index < ids.Count; index++)
        {
            string id = ids[index];
            if (id == null)
            {
                throw new ArgumentException($"The '{name}' id list contains a null id at index {index}.", nameof(ids));
            }

            content
                .Append(Encoding.UTF8.GetByteCount(id).ToString(CultureInfo.InvariantCulture))
                .Append(':')
                .Append(id)
                .Append('\n');
        }
    }
}
