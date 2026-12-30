using System;
using System.Collections.Generic;

/// <summary>
/// Tracks the progress of a single objective within a mission.
/// </summary>
public struct ObjectiveProgressState
{
    public int CurrentAmount;
    public string ExpeditionId;
    public List<string> RecordedUniqueKeys;

    public ObjectiveProgressState(int initialAmount, string expeditionId = null, IEnumerable<string> recordedUniqueKeys = null)
    {
        CurrentAmount = initialAmount;
        ExpeditionId = expeditionId;
        RecordedUniqueKeys = CloneUniqueKeys(recordedUniqueKeys);
    }

    public bool ContainsUniqueKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || RecordedUniqueKeys == null)
        {
            return false;
        }

        for (int i = 0; i < RecordedUniqueKeys.Count; i++)
        {
            if (string.Equals(RecordedUniqueKeys[i], key, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public ObjectiveProgressState WithAddedUniqueKey(string key, int newAmount)
    {
        List<string> nextKeys = CloneUniqueKeys(RecordedUniqueKeys) ?? new List<string>(1);
        if (!string.IsNullOrWhiteSpace(key))
        {
            bool exists = false;
            for (int i = 0; i < nextKeys.Count; i++)
            {
                if (string.Equals(nextKeys[i], key, StringComparison.OrdinalIgnoreCase))
                {
                    exists = true;
                    break;
                }
            }

            if (!exists)
            {
                nextKeys.Add(key);
            }
        }

        return new ObjectiveProgressState(newAmount, ExpeditionId, nextKeys);
    }

    public ObjectiveProgressState Clone() =>
        new ObjectiveProgressState(CurrentAmount, ExpeditionId, RecordedUniqueKeys);

    private static List<string> CloneUniqueKeys(IEnumerable<string> keys)
    {
        if (keys == null)
        {
            return null;
        }

        List<string> copy = null;
        foreach (string key in keys)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            copy ??= new List<string>();
            copy.Add(key);
        }

        return copy;
    }
}
