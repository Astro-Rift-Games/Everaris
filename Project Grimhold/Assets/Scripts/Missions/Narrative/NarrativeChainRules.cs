using System.Collections.Generic;

/// <summary>
/// Pure domain rules governing NPC narrative chain progression, sequential unlocking,
/// single-active-mission constraints, and dynamic dialogue selection (US-100).
/// </summary>
public static class NarrativeChainRules
{
    public static bool IsStepClaimed(
        NarrativeChainDefinition chain,
        int stepIndex,
        NarrativeChainProgressState progress,
        IReadOnlyList<MissionInstanceState> activeMissions)
    {
        if (chain == null || chain.Steps == null || stepIndex < 0 || stepIndex >= chain.Steps.Count)
        {
            return false;
        }

        MissionDefinition mission = chain.Steps[stepIndex]?.Mission;
        if (mission == null || !mission.MissionId.IsValid)
        {
            return false;
        }

        if (progress != null && progress.HasClaimed(mission.MissionId))
        {
            return true;
        }

        if (activeMissions != null)
        {
            for (int i = 0; i < activeMissions.Count; i++)
            {
                if (activeMissions[i] != null &&
                    activeMissions[i].MissionId == mission.MissionId &&
                    activeMissions[i].State == MissionState.Reclamada)
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static bool IsPrerequisiteMet(
        NarrativeChainDefinition chain,
        int stepIndex,
        NarrativeChainProgressState progress,
        IReadOnlyList<MissionInstanceState> activeMissions)
    {
        if (chain == null || chain.Steps == null || stepIndex < 0 || stepIndex >= chain.Steps.Count)
        {
            return false;
        }

        return stepIndex == 0 || IsStepClaimed(chain, stepIndex - 1, progress, activeMissions);
    }

    public static bool HasOtherActiveStepInChain(
        NarrativeChainDefinition chain,
        MissionId candidateMissionId,
        IReadOnlyList<MissionInstanceState> activeMissions)
    {
        if (chain == null || chain.Steps == null || activeMissions == null)
        {
            return false;
        }

        for (int s = 0; s < chain.Steps.Count; s++)
        {
            MissionDefinition stepMission = chain.Steps[s]?.Mission;
            if (stepMission == null || !stepMission.MissionId.IsValid || stepMission.MissionId == candidateMissionId)
            {
                continue;
            }

            for (int a = 0; a < activeMissions.Count; a++)
            {
                MissionInstanceState instance = activeMissions[a];
                if (instance != null &&
                    instance.MissionId == stepMission.MissionId &&
                    (instance.State == MissionState.Activa ||
                     instance.State == MissionState.PendienteDeReclamar ||
                     instance.State == MissionState.Completada))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static bool CanAcceptStep(
        NarrativeChainDefinition chain,
        int stepIndex,
        MissionRank currentRank,
        NarrativeChainProgressState progress,
        IReadOnlyList<MissionInstanceState> activeMissions,
        out string reason)
    {
        reason = null;
        if (chain == null || chain.Steps == null || stepIndex < 0 || stepIndex >= chain.Steps.Count)
        {
            reason = "Paso de cadena inválido.";
            return false;
        }

        MissionDefinition mission = chain.Steps[stepIndex]?.Mission;
        if (mission == null || !mission.MissionId.IsValid)
        {
            reason = "La misión del paso no está configurada.";
            return false;
        }

        if (IsStepClaimed(chain, stepIndex, progress, activeMissions))
        {
            reason = "Esta misión narrativa ya fue completada.";
            return false;
        }

        if (!IsPrerequisiteMet(chain, stepIndex, progress, activeMissions))
        {
            MissionDefinition previous = chain.Steps[stepIndex - 1]?.Mission;
            reason = previous != null
                ? $"Debés completar y reclamar primero '{previous.Title}'."
                : "Debés completar y reclamar la misión anterior de esta cadena.";
            return false;
        }

        if (HasOtherActiveStepInChain(chain, mission.MissionId, activeMissions))
        {
            reason = "Ya tenés otra misión activa perteneciente a esta cadena.";
            return false;
        }

        if (mission.RankRequired > currentRank)
        {
            reason = $"Requiere rango de gremio {mission.RankRequired} (actual: {currentRank}).";
            return false;
        }

        return true;
    }

    public static NarrativeChainStatus Evaluate(
        NarrativeChainDefinition chain,
        MissionRank currentRank,
        NarrativeChainProgressState progress,
        IReadOnlyList<MissionInstanceState> activeMissions)
    {
        if (chain == null || chain.Steps == null || chain.Steps.Count == 0)
        {
            return new NarrativeChainStatus(
                chain,
                NarrativeChainState.Completada,
                0,
                0,
                null,
                null,
                chain?.CompletedDialogue,
                true,
                MissionRank.E);
        }

        int totalSteps = chain.Steps.Count;
        int nextStepIndex = 0;
        while (nextStepIndex < totalSteps && IsStepClaimed(chain, nextStepIndex, progress, activeMissions))
        {
            nextStepIndex++;
        }

        if (nextStepIndex >= totalSteps)
        {
            DialogueSequence finalDialogue = chain.CompletedDialogue ?? FindFallbackDialogue(chain);
            return new NarrativeChainStatus(
                chain,
                NarrativeChainState.Completada,
                totalSteps,
                totalSteps,
                null,
                null,
                finalDialogue,
                true,
                MissionRank.E);
        }

        NarrativeChainStepDefinition step = chain.Steps[nextStepIndex];
        MissionDefinition mission = step?.Mission;
        MissionInstanceState instance = FindInstance(mission?.MissionId ?? default, activeMissions);
        MissionRank requiredRank = mission != null ? mission.RankRequired : MissionRank.E;
        bool rankSufficient = requiredRank <= currentRank;

        if (instance != null && instance.State == MissionState.PendienteDeReclamar)
        {
            DialogueSequence seq = step?.ReadyToClaimDialogue ?? step?.OfferDialogue ?? chain.CompletedDialogue;
            return new NarrativeChainStatus(
                chain,
                NarrativeChainState.ListaParaReclamar,
                nextStepIndex,
                totalSteps,
                step,
                instance,
                seq,
                rankSufficient,
                requiredRank);
        }

        if (instance != null && instance.State == MissionState.Activa)
        {
            DialogueSequence seq = step?.InProgressDialogue ?? step?.OfferDialogue;
            return new NarrativeChainStatus(
                chain,
                NarrativeChainState.MisionActiva,
                nextStepIndex,
                totalSteps,
                step,
                instance,
                seq,
                rankSufficient,
                requiredRank);
        }

        NarrativeChainState offerState = nextStepIndex == 0
            ? NarrativeChainState.SinIniciar
            : NarrativeChainState.SiguientePasoDisponible;

        return new NarrativeChainStatus(
            chain,
            offerState,
            nextStepIndex,
            totalSteps,
            step,
            instance,
            step?.OfferDialogue,
            rankSufficient,
            requiredRank);
    }

    private static MissionInstanceState FindInstance(MissionId missionId, IReadOnlyList<MissionInstanceState> activeMissions)
    {
        if (!missionId.IsValid || activeMissions == null)
        {
            return null;
        }

        for (int i = 0; i < activeMissions.Count; i++)
        {
            if (activeMissions[i] != null && activeMissions[i].MissionId == missionId)
            {
                return activeMissions[i];
            }
        }

        return null;
    }

    private static DialogueSequence FindFallbackDialogue(NarrativeChainDefinition chain)
    {
        if (chain?.Steps == null || chain.Steps.Count == 0) return null;
        for (int i = chain.Steps.Count - 1; i >= 0; i--)
        {
            var s = chain.Steps[i];
            if (s?.ReadyToClaimDialogue != null) return s.ReadyToClaimDialogue;
            if (s?.OfferDialogue != null) return s.OfferDialogue;
        }

        return null;
    }
}
