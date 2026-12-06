using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// Maintains the set of disconnected participants that are retained in the Raid.
/// </summary>
public sealed class DisconnectedParticipantRegistry
{
    private readonly List<NetworkObject> _retainedParticipants = new();

    public IReadOnlyList<NetworkObject> RetainedParticipants => _retainedParticipants;

    public void Clear()
    {
        _retainedParticipants.Clear();
    }

    public void Retain(NetworkObject participantObject)
    {
        if (participantObject != null && !_retainedParticipants.Contains(participantObject))
        {
            _retainedParticipants.Add(participantObject);
        }
    }

    public bool IsRetained(ProfileId profileId)
    {
        return TryGetRetainedParticipant(profileId, out _);
    }

    public bool TryGetRetainedParticipant(ProfileId profileId, out NetworkObject participantObject)
    {
        foreach (NetworkObject retained in _retainedParticipants)
        {
            if (retained != null && retained.IsValid &&
                retained.TryGetBehaviour(out NetworkRaidParticipant participant) &&
                participant.ProfileId.ToString() == profileId.Value)
            {
                participantObject = retained;
                return true;
            }
        }

        participantObject = null;
        return false;
    }

    /// <summary>
    /// FIX-47: Resolves a retained disconnected participant by immutable <see cref="RaidParticipantId"/>
    /// so team extraction requirements continue to include retained disconnected teammates.
    /// </summary>
    public bool TryGetRetainedParticipant(RaidParticipantId participantId, out NetworkRaidParticipant participant)
    {
        participant = null;
        if (!participantId.IsValid)
        {
            return false;
        }

        for (int index = 0; index < _retainedParticipants.Count; index++)
        {
            NetworkObject retained = _retainedParticipants[index];
            if (retained != null && retained.IsValid &&
                retained.TryGetBehaviour(out NetworkRaidParticipant candidate) &&
                candidate.RaidParticipantId == participantId)
            {
                participant = candidate;
                return true;
            }
        }

        return false;
    }

    public void Remove(ProfileId profileId)
    {
        for (int i = _retainedParticipants.Count - 1; i >= 0; i--)
        {
            NetworkObject retained = _retainedParticipants[i];
            if (retained != null && retained.IsValid &&
                retained.TryGetBehaviour(out NetworkRaidParticipant participant) &&
                participant.ProfileId.ToString() == profileId.Value)
            {
                _retainedParticipants.RemoveAt(i);
                break;
            }
        }
    }

    /// <summary>
    /// Decides what a retained entry is. A participant defeated while disconnected stays retained so it
    /// can be readmitted (TASK-327), but only a Raiding one is still unresolved; null, invalid,
    /// Extracted and Aborted entries are dropped.
    /// </summary>
    public static RetainedParticipantDisposition ClassifyEntry(bool isResolvable, RaidParticipantState state)
    {
        if (!isResolvable)
        {
            return RetainedParticipantDisposition.Drop;
        }

        return state switch
        {
            RaidParticipantState.Raiding => RetainedParticipantDisposition.KeepUnresolved,
            RaidParticipantState.Defeated => RetainedParticipantDisposition.KeepReadmittable,
            _ => RetainedParticipantDisposition.Drop
        };
    }

    /// <summary>
    /// Checks if there is any retained participant still unresolved (Raiding). A retained Defeated
    /// participant is kept but does not count, so Raid closure ignores it.
    /// As a side effect, removes from tracking any entry that is no longer resolvable or retainable.
    /// </summary>
    public bool HasUnresolvedRetainedParticipant()
    {
        return Prune(countDefeated: false);
    }

    /// <summary>
    /// Checks if any retained participant can still reconnect: a Raiding one, or one defeated while
    /// disconnected. Drives the in-progress session gate, which must stay open for both.
    /// As a side effect, removes from tracking any entry that is no longer resolvable or retainable.
    /// </summary>
    public bool HasReadmittableRetainedParticipant()
    {
        return Prune(countDefeated: true);
    }

    private bool Prune(bool countDefeated)
    {
        bool found = false;
        for (int index = _retainedParticipants.Count - 1; index >= 0; index--)
        {
            NetworkObject participantObject = _retainedParticipants[index];
            NetworkRaidParticipant participant = null;
            bool isResolvable = participantObject != null &&
                                participantObject.IsValid &&
                                participantObject.TryGetBehaviour(out participant);
            RetainedParticipantDisposition disposition = ClassifyEntry(
                isResolvable,
                isResolvable ? participant.State : RaidParticipantState.Raiding);

            switch (disposition)
            {
                case RetainedParticipantDisposition.Drop:
                    _retainedParticipants.RemoveAt(index);
                    break;
                case RetainedParticipantDisposition.KeepUnresolved:
                    found = true;
                    break;
                case RetainedParticipantDisposition.KeepReadmittable:
                    found |= countDefeated;
                    break;
            }
        }

        return found;
    }
}

/// <summary>What the disconnected-participant registry does with a retained entry.</summary>
public enum RetainedParticipantDisposition
{
    /// <summary>The entry is no longer resolvable or retainable and is removed.</summary>
    Drop,

    /// <summary>The participant is still Raiding and unresolved.</summary>
    KeepUnresolved,

    /// <summary>The participant was defeated while disconnected; it is kept so it can be readmitted.</summary>
    KeepReadmittable
}
