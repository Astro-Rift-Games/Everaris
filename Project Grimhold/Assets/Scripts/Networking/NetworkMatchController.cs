using Fusion;
using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

/// <summary>
/// Authoritative match coordinator that tracks the current game lifecycle phase.
/// State changes are initiated exclusively by the Host/Server.
/// This behaviour is spawned by Fusion and lives on the runner's network hierarchy.
/// </summary>
[DisallowMultipleComponent]
public sealed class NetworkMatchController : NetworkBehaviour
{
    private const float ExpectedAdmissionTimeoutSeconds = RaidAdmissionWindows.HostAdmissionSeconds;
    public enum MatchPhase
    {
        WaitingForPlayers,
        Starting,
        InProgress,
        Closing,
        Finished
    }

    [Networked]
    public MatchPhase Phase { get; set; }

    [Networked]
    public int ExpectedAdmissionCount { get; private set; }
    [Networked]
    public TickTimer ExpectedAdmissionDeadline { get; private set; }
    [Networked]
    public NetworkString<_32> RaidGenerationId { get; private set; }

    /// <summary>
    /// Participant that took the Host role over in a Host Migration (TASK-403). Invalid until the first one: the Host is then the
    /// one frozen in <see cref="RaidLaunchContext.HostProfileId"/>. A later migration reads it to know which Host departed.
    /// </summary>
    [Networked]
    public RaidParticipantId OperationalHostParticipantId { get; private set; }

    [Networked]
    public RaidClosureState ClosureState { get; private set; }

    [Networked]
    public RaidClosureReason ClosureReason { get; private set; }

    [Networked]
    public int CleanupFailureCount { get; private set; }

    public const float DefaultPersistenceTimeoutSeconds = 15f;

    [Networked]
    public TickTimer PersistenceDeadline { get; private set; }

    private bool _hasObservedParticipant;
    private bool _cleanupAttempted;
    private bool _clientAdmissionSubmitted;
    private bool _clientAdmissionNotReadyTraced;
    private readonly Dictionary<PlayerRef, RaidAdmissionPayloadAssembler> _pendingAdmissionAssemblies = new();

    public override void Spawned()
    {
        var spawnManager = Runner.GetComponent<NetworkSpawnManager>();
        if (spawnManager == null)
        {
            Debug.LogError("[NetworkMatchController] Spawned: NetworkSpawnManager is missing on the runner. This is a fatal composition error.");
            return;
        }

        // Auto-register to the local spawn manager
        spawnManager.BindMatchController(this);

        if (HasStateAuthority)
        {
            if (spawnManager.ShouldInitializeMatchPhase)
            {
                Phase = MatchPhase.WaitingForPlayers;
                ClosureState = RaidClosureState.None;
                CleanupFailureCount = 0;
                Debug.Log("[NetworkMatchController] Spawned with StateAuthority. Phase initialized to WaitingForPlayers.");
            }
            else
            {
                Debug.Log($"[NetworkMatchController] Spawned with StateAuthority on HostMigrationResume. Phase untouched (currently {Phase}).");
            }
        }
        else
        {
            Debug.Log($"[NetworkMatchController] Spawned on Client. Current Phase: {Phase}.");
            TrySubmitClientAdmissionPayload();
        }
    }

    /// <summary>
    /// Initializes the runner-scoped generation identity before the first participant spawn.
    /// </summary>
    public void InitializeRaidGeneration(string raidGenerationId)
    {
        if (!HasStateAuthority || Phase != MatchPhase.WaitingForPlayers ||
            string.IsNullOrWhiteSpace(raidGenerationId))
        {
            return;
        }

        RaidGenerationId = raidGenerationId;
    }

    /// <summary>
    /// Configures a raid whose gameplay scene was loaded as part of StartGame.
    /// It closes admission only after the complete frozen manifest cohort has connected.
    /// </summary>
    public void ConfigurePreloadedRaidAdmission(int expectedAdmissionCount)
    {
        if (!HasStateAuthority || Phase != MatchPhase.WaitingForPlayers || expectedAdmissionCount <= 0)
        {
            return;
        }

        ExpectedAdmissionCount = expectedAdmissionCount;
        ExpectedAdmissionDeadline = TickTimer.CreateFromSeconds(Runner, ExpectedAdmissionTimeoutSeconds);
    }

    /// <summary>
    /// Determines whether every profile frozen in Town completed admission and player bootstrap.
    /// There is intentionally no elapsed-time condition in this policy.
    /// </summary>
    public static bool IsExpectedCohortAdmitted(int expectedAdmissionCount, int admittedProfileCount) =>
        expectedAdmissionCount > 0 && admittedProfileCount >= expectedAdmissionCount;
    /// <summary>
    /// Authoritatively starts the already-loaded raid and executes its one-time
    /// initial PvPvE bootstrap without reloading Gameplay.
    /// </summary>
    public bool TryStartRaid()
    {
        if (!HasStateAuthority || Phase != MatchPhase.WaitingForPlayers)
        {
            return false;
        }

        NetworkSpawnManager spawnManager = Runner.GetComponent<NetworkSpawnManager>();
        if (spawnManager == null)
        {
            return false;
        }

        // S10: a Duo expedition never starts as Solo. The next tick aborts the admission (FixedUpdateNetwork).
        if (spawnManager.HasLostRequiredAdmissionMember)
        {
            Debug.LogWarning(
                "[NetworkMatchController] TryStartRaid refused: a required cohort member was lost before admission completed.",
                this);
            return false;
        }

        Phase = MatchPhase.Starting;
        Runner.SessionInfo.IsOpen = false;
        Runner.SessionInfo.IsVisible = false;

        if (!spawnManager.TryExecuteInitialRaidBootstrap(out string failure))
        {
            Debug.LogError($"[NetworkMatchController] Initial raid bootstrap failed: {failure}", this);
            spawnManager.AbortRaidingParticipantsForClosure();
            BeginClosure(RaidClosureReason.BootstrapFailure);
            return false;
        }

        Phase = MatchPhase.InProgress;
        Debug.Log("[NetworkMatchController] Raid started after successful initial bootstrap.", this);
        return true;
    }

    /// <summary>
    /// Reopens or closes the session gate while the match is in progress,
    /// allowing or denying reconnections. Returns the policy decision so callers can
    /// re-apply it later when the controller is not ready yet.
    /// </summary>
    public RaidSessionGateDecision SetSessionReopenState(bool isOpen, RaidSessionGateTracker tracker)
    {
        RaidSessionGateDecision decision = RaidSessionGatePolicy.Evaluate(
            isOpen, HasStateAuthority, Phase);
        if (!decision.IsApplicable)
        {
            return decision;
        }

        // FIX-51: decide from the last value requested, not the observed SessionInfo.IsOpen,
        // which can still report the previous value right after a write.
        if (tracker.ShouldWrite(decision.TargetIsOpen))
        {
            Runner.SessionInfo.IsOpen = decision.TargetIsOpen;
            tracker.MarkRequested(decision.TargetIsOpen);
            Debug.Log($"[NetworkMatchController] Session IsOpen set to {decision.TargetIsOpen}.", this);
        }

        return decision;
    }

    public override void FixedUpdateNetwork()
    {
        if (!HasStateAuthority)
        {
            if (Phase == MatchPhase.WaitingForPlayers && !_clientAdmissionSubmitted)
            {
                TrySubmitClientAdmissionPayload();
            }
            return;
        }

        if (Phase == MatchPhase.InProgress)
        {
            NetworkSpawnManager activeSpawnManager = Runner.GetComponent<NetworkSpawnManager>();
            activeSpawnManager?.ReapplyDeferredSessionGate();
            if (activeSpawnManager != null &&
                activeSpawnManager.IsHostMigrationRecoveryInProgress)
            {
                return;
            }

            if (activeSpawnManager != null &&
                (activeSpawnManager.HasAdmittedRaidParticipants || _hasObservedParticipant))
            {
                _hasObservedParticipant |= activeSpawnManager.HasRaidingParticipants;
                if (_hasObservedParticipant && !activeSpawnManager.HasRaidingParticipants)
                {
                    BeginClosure(RaidClosureReason.NaturalCompletion);
                }
            }

            return;
        }

        if (Phase == MatchPhase.Closing)
        {
            AdvanceClosure();
            return;
        }

        if (Phase != MatchPhase.WaitingForPlayers || ExpectedAdmissionCount <= 0)
        {
            return;
        }

        NetworkSpawnManager spawnManager = Runner.GetComponent<NetworkSpawnManager>();
        bool cohortAdmitted = spawnManager != null &&
            IsExpectedCohortAdmitted(ExpectedAdmissionCount, spawnManager.ReadyRaidProfileCount);

        RaidAdmissionAbortDecision abortDecision = RaidAdmissionAbortPolicy.Evaluate(
            Phase,
            cohortAdmitted,
            ExpectedAdmissionDeadline.Expired(Runner),
            spawnManager != null && spawnManager.HasLostRequiredAdmissionMember);
        if (abortDecision != RaidAdmissionAbortDecision.None)
        {
            AbortAdmission(abortDecision, spawnManager);
            return;
        }

        if (cohortAdmitted)
        {
            ClosePreloadedRaidAdmission();
        }
    }

    /// <summary>
    /// Single abort routine of a Waiting admission: the Host admission deadline and the loss of a required
    /// member both close admission and start the <see cref="RaidClosureReason.BootstrapFailure"/> closure.
    /// </summary>
    private void AbortAdmission(RaidAdmissionAbortDecision decision, NetworkSpawnManager spawnManager)
    {
        string cause = decision == RaidAdmissionAbortDecision.RequiredMemberLost
            ? "A required cohort member left or was rejected before admission completed."
            : $"Expected admission deadline ({ExpectedAdmissionTimeoutSeconds}s) expired.";
        Debug.LogWarning(
            $"[NetworkMatchController] Aborting raid admission ({decision}). {cause} " +
            $"ReadyProfiles={spawnManager?.ReadyRaidProfileCount ?? 0}/{ExpectedAdmissionCount}. " +
            $"PendingAdmissionAssemblies={_pendingAdmissionAssemblies.Count}.",
            this);
        Phase = MatchPhase.Starting;
        Runner.SessionInfo.IsOpen = false;
        Runner.SessionInfo.IsVisible = false;
        spawnManager?.AbortRaidingParticipantsForClosure();
        BeginClosure(RaidClosureReason.BootstrapFailure);
    }

    /// <summary>
    /// Restores the non-networked participant-observation latch after a migration snapshot.
    /// Natural completion remains suspended by the spawn manager until roster sealing ends.
    /// </summary>
    internal void RestoreHostMigrationParticipantObservation(bool snapshotHadRaidingParticipant)
    {
        if (!HasStateAuthority)
        {
            throw new InvalidOperationException(
                "Only State Authority can restore Host Migration participant observation.");
        }

        _hasObservedParticipant |= snapshotHadRaidingParticipant;
    }

    /// <summary>State Authority: records the participant that now runs the Raid as the replacement Host.</summary>
    internal void SetOperationalHost(RaidParticipantId participantId)
    {
        if (!HasStateAuthority)
        {
            throw new InvalidOperationException("Only State Authority can record the operational Host.");
        }

        OperationalHostParticipantId = participantId;
    }

    private void BeginClosure(RaidClosureReason reason)
    {
        bool validPhase = Phase == MatchPhase.InProgress ||
                          (Phase == MatchPhase.Starting && reason == RaidClosureReason.BootstrapFailure);
        if (!validPhase || !HasStateAuthority)
        {
            return;
        }

        Runner.SessionInfo.IsOpen = false;
        Runner.SessionInfo.IsVisible = false;
        ClosureReason = reason;
        ClosureState = RaidClosureState.AwaitingPersistence;
        Phase = MatchPhase.Closing;
        PersistenceDeadline = TickTimer.CreateFromSeconds(Runner, DefaultPersistenceTimeoutSeconds);
        Debug.Log($"[NetworkMatchController] Raid closure started: {reason}. Awaiting persistence acknowledgements.", this);
    }

    internal static bool ShouldHoldPersistenceBarrier(bool hasPendingCommits, bool timerRunning,
        bool timerExpired, out bool armTimer)
    {
        // The timer is diagnostic, not permission to discard a reachable peer's commit.
        armTimer = hasPendingCommits && !timerRunning;
        return hasPendingCommits;
    }

    private void AdvanceClosure()
    {
        NetworkSpawnManager spawnManager = Runner.GetComponent<NetworkSpawnManager>();
        if (spawnManager == null)
        {
            ClosureState = RaidClosureState.Failed;
            CleanupFailureCount++;
            return;
        }

        if (ClosureState == RaidClosureState.AwaitingPersistence)
        {
            if (ShouldHoldPersistenceBarrier(spawnManager.HasPendingExtractionCommits,
                PersistenceDeadline.IsRunning, PersistenceDeadline.Expired(Runner), out bool armTimer))
            {
                if (armTimer)
                    PersistenceDeadline = TickTimer.CreateFromSeconds(Runner, DefaultPersistenceTimeoutSeconds);
                return;
            }

            ClosureState = RaidClosureState.Cleaning;
        }

        if (ClosureState != RaidClosureState.Cleaning || _cleanupAttempted)
        {
            return;
        }

        _cleanupAttempted = true;
        bool cleanupSucceeded = spawnManager.TryCleanupRaidWorldForResults(out int failureCount);
        CleanupFailureCount = failureCount;
        ClosureState = RaidClosureState.ResultsRetained;
        Phase = MatchPhase.Finished;
        ClosureState = RaidClosureState.Finished;
        if (!cleanupSucceeded)
        {
            Debug.LogError($"[NetworkMatchController] Results world cleanup completed with {failureCount} failure(s).", this);
        }
        else
        {
            Debug.Log("[NetworkMatchController] Gameplay world cleanup completed; Results remain available.", this);
        }
    }

    private void ClosePreloadedRaidAdmission()
    {
        // Frozen-manifest/development admission reaches the same authoritative
        // Starting boundary as coded admission; it must not bypass the deferred
        // initial PvPvE bootstrap by assigning InProgress directly.
        if (!TryStartRaid())
        {
            Debug.LogError("[NetworkMatchController] Preloaded raid admission could not start the raid.", this);
        }
    }

    private void TrySubmitClientAdmissionPayload()
    {
        if (HasStateAuthority || Runner == null)
        {
            return;
        }

        if (_clientAdmissionSubmitted)
        {
            // FIX-06: the payload is sent exactly once; there is no resend.
            RaidAdmissionDiagnostics.Trace(
                Runner, "ClientPayloadSkipped", Runner.LocalPlayer, detail: "reason=already_sent_no_resend", context: this);
            return;
        }

        LocalPlayerJoinContext joinContext = Runner.GetComponent<LocalPlayerJoinContext>();
        if (joinContext == null || (!joinContext.HasRaidAdmission && !joinContext.HasAuthoritativeAdmissionTicket))
        {
            if (!_clientAdmissionNotReadyTraced)
            {
                _clientAdmissionNotReadyTraced = true;
                RaidAdmissionDiagnostics.Trace(
                    Runner,
                    "ClientPayloadNotReady",
                    Runner.LocalPlayer,
                    detail: $"joinContext={joinContext != null} (traced once; retried each tick until admission data exists)",
                    context: this);
            }

            return;
        }

        byte[] payload;
        if (joinContext.HasAuthoritativeAdmissionTicket)
        {
            payload = Encoding.UTF8.GetBytes(joinContext.AuthoritativeAdmissionTicket.RawTicket);
        }
        else if (!RaidAdmissionDataCodec.TryEncode(joinContext.RaidAdmission, out payload))
        {
            Debug.LogError("[NetworkMatchController] Failed to encode local raid admission for RPC submission.");
            return;
        }

        // Fusion rejects RPC payloads above 512 bytes; the signed ticket grows with the loadout.
        if (!RaidAdmissionPayloadChunking.TrySplit(payload, out byte[][] chunks))
        {
            Debug.LogError($"[NetworkMatchController] Raid admission payload ({payload?.Length ?? 0} bytes) cannot be chunked for RPC submission.");
            return;
        }

        _clientAdmissionSubmitted = true;
        RaidAdmissionDiagnostics.Trace(
            Runner,
            "ClientPayloadSent",
            Runner.LocalPlayer,
            joinContext.HasRaidAdmission ? joinContext.RaidAdmission.ProfileId.Value : null,
            $"bytes={payload.Length} chunks={chunks.Length} authoritative={joinContext.HasAuthoritativeAdmissionTicket} " +
            $"phase={Phase} sentOnce=true",
            this);
        Debug.Log(
            $"[NetworkMatchController] Submitting raid admission to StateAuthority " +
            $"({payload.Length} bytes in {chunks.Length} chunk(s), authoritative={joinContext.HasAuthoritativeAdmissionTicket}).");
        for (int index = 0; index < chunks.Length; index++)
        {
            RpcSubmitRaidAdmissionChunk(index, chunks.Length, chunks[index]);
        }
    }

    [Rpc(RpcSources.All, RpcTargets.StateAuthority, Channel = RpcChannel.Reliable)]
    public void RpcSubmitRaidAdmissionChunk(int chunkIndex, int chunkCount, byte[] chunk, RpcInfo info = default)
    {
        PlayerRef sender = info.Source;
        if (!_pendingAdmissionAssemblies.TryGetValue(sender, out RaidAdmissionPayloadAssembler assembler))
        {
            assembler = new RaidAdmissionPayloadAssembler();
            _pendingAdmissionAssemblies[sender] = assembler;
        }

        RaidAdmissionPayloadAssemblyResult result =
            assembler.Accept(chunkIndex, chunkCount, chunk, out byte[] admissionPayload);
        Debug.Log(
            $"[NetworkMatchController] Received admission chunk {chunkIndex + 1}/{chunkCount} from {sender} " +
            $"({chunk?.Length ?? 0} bytes). Result={result}.");
        RaidAdmissionDiagnostics.Trace(
            Runner,
            "ChunkReceived",
            sender,
            detail: $"chunk={chunkIndex + 1}/{chunkCount} bytes={chunk?.Length ?? 0} result={result}",
            context: this);

        if (result == RaidAdmissionPayloadAssemblyResult.Incomplete)
        {
            return;
        }

        _pendingAdmissionAssemblies.Remove(sender);
        if (result == RaidAdmissionPayloadAssemblyResult.Rejected)
        {
            Debug.LogWarning($"[NetworkMatchController] Malformed admission chunk stream from {sender}. Disconnecting.");
            RaidAdmissionDiagnostics.Trace(
                Runner, "DisconnectIssued", sender, detail: "reason=malformed_chunk_stream", context: this);
            Runner.Disconnect(sender);
            return;
        }

        HandleRemoteAdmissionPayload(sender, admissionPayload);
    }

    private void HandleRemoteAdmissionPayload(PlayerRef sender, byte[] admissionPayload)
    {
        Debug.Log($"[NetworkMatchController] Reassembled raid admission from {sender} (payload: {admissionPayload?.Length ?? 0} bytes).");

        NetworkSpawnManager spawnManager = Runner != null ? Runner.GetComponent<NetworkSpawnManager>() : null;
        if (spawnManager == null)
        {
            Debug.LogError("[NetworkMatchController] Spawn manager missing when handling admission RPC.");
            return;
        }

        if (!spawnManager.TryHandleRemoteAdmissionPayload(sender, admissionPayload))
        {
            Debug.LogWarning($"[NetworkMatchController] Remote admission payload from {sender} was rejected. Disconnecting.");
            RaidAdmissionDiagnostics.Trace(
                Runner, "DisconnectIssued", sender, detail: "reason=payload_rejected_no_resend", context: this);
            Runner.Disconnect(sender);
        }
    }
}

/// <summary>Authoritative progress of a raid generation after admission closes.</summary>
public enum RaidClosureState : byte
{
    None = 0,
    AwaitingPersistence = 1,
    Cleaning = 2,
    ResultsRetained = 3,
    Finished = 4,
    Failed = 5
}

/// <summary>Reason that State Authority started closing the raid generation.</summary>
public enum RaidClosureReason : byte
{
    NaturalCompletion = 0,
    // 1 was the removed Host cancellation; the value stays reserved so [Networked] bytes keep meaning.
    BootstrapFailure = 2
}
