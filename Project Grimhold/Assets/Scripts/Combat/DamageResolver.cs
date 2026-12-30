using Fusion;
using UnityEngine;

/// <summary>
/// Concrete implementation of IDamageResolver as a NetworkBehaviour to operate authoritatively
/// within the Photon Fusion session.
/// Works for both Player and Enemy entities since it resolves damage through the EntityRegistry
/// which registers all IDamageable entities regardless of type.
/// </summary>
[DisallowMultipleComponent]
public sealed class DamageResolver : NetworkBehaviour, IDamageResolver
{
    private EntityRegistry _registry;
    private NetworkSpawnManager _spawnManager;
    [SerializeField, Min(0f)] private float _allyDamageMultiplier = 1f;

    // Explicit test seams; production composition remains runner-scoped.
    internal System.Func<IDamageable, PlayerCharacter> AsPlayer { get; set; } = d => d as PlayerCharacter;
    internal delegate bool TryAreInitialTeammatesDelegate(PlayerCharacter left, PlayerCharacter right, out bool areTeammates);
    internal TryAreInitialTeammatesDelegate TryAreInitialTeammates { get; set; } =
        AbilityAllyAffiliation.TryAreInitialTeammates;

    internal System.Func<PlayerCharacter, PlayerCharacter, bool> AreInitialTeammates
    {
        get => (left, right) => TryAreInitialTeammates != null && TryAreInitialTeammates(left, right, out bool allies) && allies;
        set => TryAreInitialTeammates = (PlayerCharacter left, PlayerCharacter right, out bool allies) =>
        {
            if (value == null)
            {
                allies = false;
                return false;
            }
            allies = value(left, right);
            return true;
        };
    }
    internal System.Func<bool> FriendlyFireEnabled { get; set; }

    private bool ResolveFriendlyFireEnabled() => FriendlyFireEnabled != null
        ? FriendlyFireEnabled()
        : _spawnManager != null && _spawnManager.TryGetRaidFriendlyFireEnabled(out bool enabled) && enabled;

    private void Awake()
    {
    }

    public override void Spawned()
    {
        _registry = Runner != null ? Runner.GetComponent<EntityRegistry>() : null;
        if (_registry == null)
        {
            Debug.LogError($"{nameof(DamageResolver)}: EntityRegistry component was not found on the NetworkRunner GameObject.", this);
        }

        _spawnManager = Runner != null ? Runner.GetComponent<NetworkSpawnManager>() : null;
    }

    /// <summary>
    /// Resolves a damage request by locating the entity, applying general validations,
    /// and delegating the actual application to the entity authoritatively.
    /// Works for any IDamageable entity (Player, Enemy, NPC, etc.) registered in the EntityRegistry.
    /// </summary>
    public DamageResult Resolve(in DamageRequest request)
    {
        // 1. Validate self-damage and finite non-negative amount
        if (request.AttackerId == request.TargetId)
        {
            return CompleteResolution(request, new DamageResult(
                request.TargetId,
                false,
                0f,
                0f,
                false,
                DamageFailureReason.SelfDamageRejected
            ));
        }

        if (!DamageImpactRules.IsValidDamageAmount(request.Amount))
        {
            return CompleteResolution(request, new DamageResult(
                request.TargetId,
                false,
                0f,
                0f,
                false,
                DamageFailureReason.InvalidAmount
            ));
        }

        if (_registry == null)
        {
            return CompleteResolution(request, new DamageResult(
                request.TargetId,
                false,
                0f,
                0f,
                false,
                DamageFailureReason.TargetUnavailable
            ));
        }

        // 2. Locate target entity (works for any IDamageable: Player, Enemy, etc.)
        if (!_registry.TryGetDamageable(request.TargetId, out IDamageable target))
        {
            return CompleteResolution(request, new DamageResult(
                request.TargetId,
                false,
                0f,
                0f,
                false,
                DamageFailureReason.InvalidTarget
            ));
        }

        PlayerCharacter targetPlayer = AsPlayer != null ? AsPlayer(target) : target as PlayerCharacter;
        PlayerCharacter attackerPlayer = null;
        if (request.AttackerId.Value != 0 && targetPlayer != null &&
            _registry.TryGetDamageable(request.AttackerId, out IDamageable source))
        {
            attackerPlayer = AsPlayer != null ? AsPlayer(source) : source as PlayerCharacter;
        }

        bool isAlly = false;
        if (targetPlayer != null && attackerPlayer != null)
        {
            if (TryAreInitialTeammates != null && TryAreInitialTeammates(attackerPlayer, targetPlayer, out bool areTeammates))
            {
                isAlly = areTeammates;
            }
            else
            {
                // FIX-79 / Doc 19: Unresolved affiliation fails protective (assumes ally)
                isAlly = true;
            }
        }

        // PvE enemies never damage other PvE enemies (neither melee contact, projectiles, nor AoE).
        if (!request.BypassFriendlyFire &&
            target is IAbilityEnemyTarget &&
            request.AttackerId.Value != 0 &&
            request.EnvironmentalHazardId.Value == 0 &&
            _registry.TryGetDamageable(request.AttackerId, out IDamageable attackerDamageable) &&
            attackerDamageable is IAbilityEnemyTarget)
        {
            return CompleteResolution(request, new DamageResult(request.TargetId, false, 0f, 0f,
                false, DamageFailureReason.FriendlyFireBlocked));
        }
        bool bypassFriendlyFire = request.BypassFriendlyFire && request.DamageType == DamageType.TrueDamage;
        if (!bypassFriendlyFire && FriendlyFireRules.IsBlocked(isAlly, ResolveFriendlyFireEnabled()))
        {
            return CompleteResolution(request, new DamageResult(request.TargetId, false, 0f, 0f,
                false, DamageFailureReason.FriendlyFireBlocked));
        }

        // Always reconstruct: callers cannot opt into the protected ally path themselves.
        // Unmitigated fall TrueDamage is never scaled down by friendly-fire rules (Doc 24 §8).
        // The elemental component rides along as element and level: its base is derived from the (scaled) amount, so the ally
        // multiplier scales it with the base part (TASK-348).
        float resolvedAmount = bypassFriendlyFire
            ? request.Amount
            : FriendlyFireRules.ScaleDamage(request.Amount, isAlly, _allyDamageMultiplier);
        EntityId resolvedAttackerId = bypassFriendlyFire && isAlly ? default : request.AttackerId;
        var resolvedRequest = new DamageRequest(resolvedAttackerId, request.TargetId,
            resolvedAmount,
            request.DamageType, request.Direction, request.HitPoint, request.SimulationTick,
            request.KnockbackForce, !bypassFriendlyFire && isAlly, request.EmpowerSourceId, request.EnvironmentalHazardId,
            request.WeaponTag, request.BypassFriendlyFire, request.ElementalElement,
            request.SecondaryMagicalAmount, request.SecondaryElementalElement);

        // 3. Verify target can receive damage
        if (!target.CanReceiveDamage)
        {
            return CompleteResolution(request, new DamageResult(
                request.TargetId,
                false,
                0f,
                0f,
                false,
                DamageFailureReason.TargetUnavailable
            ));
        }

        // Doc 18 §4.3: capture eligibility before this hit can transition Active to Downed.
        bool knockbackEligibleAtImpact = target is IKnockbackReceiver receiver && receiver.IsKnockbackEligible;

        // Reserve depletion clears IsDowned before ApplyDamage returns, so capture both sides.
        bool wasDowned = target is PlayerCharacter { IsDowned: true };
        // 4. Delegate damage application and handle authority validation within IDamageable
        DamageResult result = target.ApplyDamage(resolvedRequest);

        // 5. Apply knockback to the target when the impact is valid for secondary effects
        //    (including zero-effective-damage hits that passed integral checks, Doc 18 §4.2).
        //    IKnockbackReceiver is implemented by CharacterBase, which delegates to
        //    the movement motor. Breakables do not implement IKnockbackReceiver.
        if (DamageImpactRules.IsValidImpactForSecondaryEffects(resolvedRequest.Amount, in result) &&
            request.KnockbackForce > 0f &&
            target is IKnockbackReceiver knockbackReceiver)
        {
            EntityElevationNetworkController targetElevation =
                _registry.TryGetElevationProvider(request.TargetId, out IElevationProvider targetElevProvider)
                    ? targetElevProvider as EntityElevationNetworkController
                    : (target is Component targetComp ? targetComp.GetComponent<EntityElevationNetworkController>() : null);

            float postResistanceKnockback = target is CharacterBase targetCharBase
                ? targetCharBase.ComputeEffectiveKnockbackPower(request.KnockbackForce)
                : request.KnockbackForce;

            if (targetElevation != null &&
                targetElevation.TryHandleKnockbackWhileClimbingAuthoritative(postResistanceKnockback, request.AttackerId))
            {
                // Climbing detachment into Falling preserves attacker credit directly on EntityElevationNetworkController.
            }
            else
            {
                KnockbackDecision decision = knockbackReceiver.ReceiveKnockback(new KnockbackRequest(
                    request.Direction, request.KnockbackForce, knockbackEligibleAtImpact));
                RecordAcceptedKnockbackCause(request, target, decision);
                if (targetElevation != null &&
                    (decision == KnockbackDecision.Started || decision == KnockbackDecision.Replaced))
                {
                    targetElevation.RecordKnockbackAttackerAuthoritative(request.AttackerId, request.SimulationTick);
                }
            }
        }

        // 6. Alert enemy targets aggro'd by a player hit.
        //    IAggroReceiver is implemented by EnemyMovementAIController (a sibling component).
        //    Only player-sourced damage triggers the pursuit bypass; traps and
        //    breakable objects do not because they are not registered as PlayerCharacter.
        if (result.IsApplied && result.AppliedDamage > 0f && !isAlly &&
            target is MonoBehaviour mb &&
            mb.TryGetComponent(out IAggroReceiver aggroReceiver) &&
            _registry != null &&
            _registry.IsPlayerEntity(request.AttackerId) &&
            _registry.TryGetTransform(request.AttackerId, out Transform attackerTransform))
        {
            aggroReceiver.ReceiveAggroAlert(request.AttackerId, attackerTransform);
        }

        if (result.IsApplied && result.AppliedDamage > 0f && !isAlly && !wasDowned &&
            target is not PlayerCharacter { IsDowned: true } && HasStateAuthority &&
            request.AttackerId.Value != 0 && request.TargetId.Value != 0 && _registry != null)
        {
            if (_registry.TryGetCombatContributionTracker(request.TargetId, out ICombatContributionTracker tracker))
            {
                if (_registry.TryGetDamageable(request.AttackerId, out IDamageable attacker) &&
                    attacker is PlayerCharacter player)
                {
                    RaidAvatarParticipantLink participantLink = player.GetComponent<RaidAvatarParticipantLink>();
                    if (participantLink != null &&
                        participantLink.TryResolveParticipant(out NetworkRaidParticipant participant) &&
                        participant.RaidParticipantId.IsValid &&
                        (target is PlayerCharacter ||
                         (participant.TryResolveCurrentAvatar(out NetworkObject currentAvatar) && currentAvatar == player.Object)))
                    {
                        tracker.TryRecordContribution(participant.RaidParticipantId, request.SimulationTick);
                        // Effective empowered basic attacks contribute only to the PvP register, never PvE.
                        if (target is PlayerCharacter && request.EmpowerSourceId.IsValid &&
                            request.EmpowerSourceId != participant.RaidParticipantId)
                        {
                            tracker.TryRecordContribution(request.EmpowerSourceId, request.SimulationTick, CombatContributionKind.Empower);
                        }
                    }
                }
            }
        }

        TryAwardFatalProgress(resolvedRequest, result);
        TryAwardFatalAssistExperience(resolvedRequest, result);
        TryAwardFatalKillExperience(resolvedRequest, result);
        TryAwardFatalMissionProgress(resolvedRequest, result);
        TryRecordFatalInstability(resolvedRequest, result);
        return CompleteResolution(resolvedRequest, result);
    }

    /// <summary>Doc 19 §8: an accepted player push may become the indirect cause of hazard exposure.</summary>
    private void RecordAcceptedKnockbackCause(in DamageRequest request, IDamageable target, KnockbackDecision decision)
    {
        if (!HasStateAuthority || target is not PlayerCharacter player || player.HazardExposureCausality == null ||
            (decision != KnockbackDecision.Started && decision != KnockbackDecision.Replaced))
        {
            return;
        }

        // Non-player displacements still replace the previous push, so they clear its pending cause.
        bool isPlayerPush = request.AttackerId.Value != 0 &&
            _registry.TryGetDamageable(request.AttackerId, out IDamageable source) && source is PlayerCharacter;
        player.HazardExposureCausality.RecordAcceptedKnockback(isPlayerPush ? request.AttackerId : default);
    }

    private void TryAwardFatalAssistExperience(in DamageRequest request, in DamageResult result)
    {
        if (!HasStateAuthority || !result.IsApplied || !result.IsFatal || _registry == null || _spawnManager == null ||
            !_registry.TryGetKillExperienceSource(request.TargetId, out IKillExperienceSource source) ||
            source.IsAssistResolutionCompleted ||
            !_registry.TryGetCombatContributionTracker(request.TargetId, out ICombatContributionTracker tracker))
        {
            return;
        }

        RaidParticipantId killerParticipantId = default;
        if (request.AttackerId.Value != 0 &&
            _registry.TryGetDamageable(request.AttackerId, out IDamageable attacker) &&
            attacker is PlayerCharacter attackerPlayer)
        {
            RaidAvatarParticipantLink link = attackerPlayer.GetComponent<RaidAvatarParticipantLink>();
            if (link != null && link.TryResolveParticipant(out NetworkRaidParticipant p))
            {
                killerParticipantId = p.RaidParticipantId;
            }
        }
        else if (request.AttackerId.Value == 0 &&
                 TryResolvePrimaryContributor(request.TargetId, request.SimulationTick, out RaidParticipantId primaryId, out _, out _))
        {
            killerParticipantId = primaryId;
        }

        var contributors = new System.Collections.Generic.HashSet<RaidParticipantId>();
        tracker.GetValidContributors(request.SimulationTick, contributors);

        int eligibleMask = 0;
        foreach (RaidParticipantId contributorId in contributors)
        {
            if (contributorId == killerParticipantId) continue;

            if (_spawnManager.TryGetRaidParticipant(contributorId, out NetworkRaidParticipant participant) &&
                participant.RaidParticipantId.IsValid &&
                participant.TryResolveCurrentAvatar(out NetworkObject currentAvatar) &&
                currentAvatar.Id.IsValid)
            {
                eligibleMask |= (1 << (contributorId.Value - 1));
            }
        }

        source.InitializeAssistCandidates(eligibleMask);

        foreach (RaidParticipantId contributorId in contributors)
        {
            if (contributorId == killerParticipantId) continue;

            if (_spawnManager.TryGetRaidParticipant(contributorId, out NetworkRaidParticipant participant))
            {
                PlayerExpeditionExperienceLedger ledger = participant.GetComponent<PlayerExpeditionExperienceLedger>();
                if (ledger != null)
                {
                    source.TryGrantAssistTo(contributorId, ledger);
                }
            }
        }
    }

    private void TryAwardFatalKillExperience(in DamageRequest request, in DamageResult result)
    {
        if (!HasStateAuthority || !result.IsApplied || !result.IsFatal || _registry == null ||
            !_registry.TryGetKillExperienceSource(request.TargetId, out IKillExperienceSource source) ||
            !source.IsAvailable)
        {
            return;
        }

        NetworkRaidParticipant participant = null;
        if (request.AttackerId.Value != 0)
        {
            if (!_registry.TryGetDamageable(request.AttackerId, out IDamageable attacker) ||
                attacker is not PlayerCharacter player)
            {
                return;
            }

            RaidAvatarParticipantLink participantLink = player.GetComponent<RaidAvatarParticipantLink>();
            if (participantLink == null ||
                !participantLink.TryResolveParticipant(out participant) ||
                !participant.TryResolveCurrentAvatar(out NetworkObject currentAvatar) ||
                currentAvatar != player.Object)
            {
                return;
            }
        }
        else if (!TryResolvePrimaryContributor(request.TargetId, request.SimulationTick, out _, out participant, out _))
        {
            return;
        }

        PlayerExpeditionExperienceLedger ledger =
            participant != null ? participant.GetComponent<PlayerExpeditionExperienceLedger>() : null;
        source.TryGrantTo(ledger);
    }

    private void TryAwardFatalProgress(in DamageRequest request, in DamageResult result)
    {
        if (!HasStateAuthority || !result.IsApplied || !result.IsFatal ||
            request.TargetId.Value == 0 || _registry == null)
        {
            return;
        }

        EntityId receiverEntityId = request.AttackerId;
        if (receiverEntityId.Value == 0)
        {
            if (!TryResolvePrimaryContributor(request.TargetId, request.SimulationTick, out _, out _, out NetworkObject primaryAvatar))
            {
                return;
            }

            receiverEntityId = new EntityId(unchecked((int)primaryAvatar.Id.Raw));
        }

        if (!_registry.TryGetExtractionProgressDefeatSource(
                request.TargetId,
                out IExtractionProgressDefeatSource defeatSource) ||
            defeatSource.ExactDefeatProgressReward <= 0f ||
            !_registry.TryGetExtractionProgressReceiver(
                receiverEntityId,
                out IExtractionProgressReceiver receiver))
        {
            return;
        }

        receiver.TryApplyContribution(ExtractionProgressContribution.FromExact(
            ExtractionProgressSourceType.Defeat,
            request.TargetId,
            defeatSource.ExactDefeatProgressReward,
            request.SimulationTick));
    }

    private bool TryResolvePrimaryContributor(
        EntityId targetId,
        int simulationTick,
        out RaidParticipantId primaryId,
        out NetworkRaidParticipant primaryParticipant,
        out NetworkObject primaryAvatar)
    {
        primaryId = default;
        primaryParticipant = null;
        primaryAvatar = null;

        if (!HasStateAuthority || _registry == null || _spawnManager == null ||
            targetId.Value == 0 || _registry.IsPlayerEntity(targetId) ||
            !_registry.TryGetCombatContributionTracker(targetId, out ICombatContributionTracker tracker))
        {
            return false;
        }

        var contributors = new System.Collections.Generic.HashSet<RaidParticipantId>();
        tracker.GetValidContributors(simulationTick, contributors);
        if (contributors.Count == 0)
        {
            return false;
        }

        int bestTick = int.MinValue;
        foreach (RaidParticipantId contributorId in contributors)
        {
            if (!_spawnManager.TryGetRaidParticipant(contributorId, out NetworkRaidParticipant candidateParticipant) ||
                candidateParticipant == null ||
                !candidateParticipant.RaidParticipantId.IsValid ||
                !candidateParticipant.TryResolveCurrentAvatar(out NetworkObject candidateAvatar) ||
                candidateAvatar == null || !candidateAvatar.Id.IsValid)
            {
                continue;
            }

            int contribTick = 0;
            tracker.TryGetLatestContribution(contributorId, out contribTick, out _);
            bool isBetter = primaryParticipant == null ||
                            contribTick > bestTick ||
                            (contribTick == bestTick && contributorId.Value < primaryId.Value);
            if (isBetter)
            {
                bestTick = contribTick;
                primaryId = contributorId;
                primaryParticipant = candidateParticipant;
                primaryAvatar = candidateAvatar;
            }
        }

        return primaryParticipant != null && primaryAvatar != null;
    }

    private DamageResult CompleteResolution(in DamageRequest request, in DamageResult result)
    {
        if (_registry != null && _registry.TryGetFeedbackSink(request.AttackerId, out IResolvedDamageFeedbackSink sink))
        {
            sink.RecordResolvedDamage(new DamageResolvedEvent(request, result));
        }

        return result;
    }

    private void TryAwardFatalMissionProgress(in DamageRequest request, in DamageResult result)
    {
        if (!HasStateAuthority || !result.IsApplied || !result.IsFatal || _registry == null)
        {
            return;
        }

        NetworkRaidParticipant participant = null;
        PlayerCharacter player = null;
        if (request.AttackerId.Value != 0)
        {
            if (!_registry.TryGetDamageable(request.AttackerId, out IDamageable attacker) ||
                attacker is not PlayerCharacter attackerPlayer)
            {
                return;
            }

            player = attackerPlayer;
            RaidAvatarParticipantLink participantLink = player.GetComponent<RaidAvatarParticipantLink>();
            if (participantLink == null ||
                !participantLink.TryResolveParticipant(out participant) ||
                !participant.TryResolveCurrentAvatar(out NetworkObject currentAvatar) ||
                currentAvatar != player.Object)
            {
                return;
            }
        }
        else if (TryResolvePrimaryContributor(request.TargetId, request.SimulationTick, out _, out participant, out NetworkObject primaryAvatar) &&
                 primaryAvatar != null)
        {
            player = primaryAvatar.GetComponent<PlayerCharacter>();
        }
        else
        {
            return;
        }

        if (_registry.TryGetMissionProgressDefeatSource(request.TargetId, out IMissionProgressDefeatSource source))
        {
            // GD-31 §2.2: Collapse reinforcements never grant mission defeat progress.
            if (IsCollapseReinforcementTarget(_registry, request.TargetId))
            {
                return;
            }

            string effectiveZoneId = ResolveDefeatZoneId(source);
            ElevationBand? enemyBand = ResolveTargetElevationBand(_registry, request.TargetId, source);
            DungeonPressurePhase? pressurePhase = ResolveCurrentPressurePhase(_registry);

            PlayerMissionContributionLedger ledger =
                participant.GetComponent<PlayerMissionContributionLedger>();
            if (ledger != null)
            {
                RecordEnemyDefeatContributions(
                    ledger,
                    source,
                    effectiveZoneId,
                    isCompanionContribution: false,
                    enemyBand,
                    pressurePhase);
            }

            TryAwardCompanionDefeatProgress(participant, player, source, effectiveZoneId, enemyBand, pressurePhase);
        }
        else if (_registry.IsPlayerEntity(request.TargetId))
        {
            if (_registry.TryGetDamageable(request.TargetId, out IDamageable victimDamageable) &&
                victimDamageable is PlayerCharacter victimPlayer &&
                victimPlayer.GetComponent<PlayerPvpCombatCreditNetworkController>() == null)
            {
                RaidParticipantId victimId = default;
                var victimLink = victimPlayer.GetComponent<RaidAvatarParticipantLink>();
                if (victimLink != null && victimLink.TryResolveParticipant(out NetworkRaidParticipant victimParticipant))
                {
                    victimId = victimParticipant.RaidParticipantId;
                }

                string pvpKey = $"pvp:{participant.RaidGenerationId.Value}:{(victimId.IsValid ? victimId.Value : request.TargetId.Value)}";
                var ledger = participant.GetComponent<PlayerMissionContributionLedger>();
                ledger?.RecordContribution(ObjectiveFamily.PvP, 1, null, null, isCompanionContribution: false, uniqueKey: pvpKey);

                DuoPartnerCredit.RecordPvpPartnerCredit(
                    Runner != null ? Runner.GetComponent<NetworkSpawnManager>() : null, participant, victimId, pvpKey);
            }
        }
    }

    internal static bool ShouldSuppressMissionDefeatForOrigin(Spawning.EnemyPopulationOrigin origin) =>
        origin == Spawning.EnemyPopulationOrigin.Reinforcement;

    private static bool IsCollapseReinforcementTarget(EntityRegistry registry, EntityId targetId)
    {
        return registry != null &&
               registry.TryGetDamageable(targetId, out IDamageable target) &&
               target is EnemyCharacter enemy &&
               ShouldSuppressMissionDefeatForOrigin(enemy.PopulationOrigin);
    }

    private static ElevationBand? ResolveTargetElevationBand(
        EntityRegistry registry,
        EntityId targetId,
        IMissionProgressDefeatSource source)
    {
        if (registry != null &&
            registry.TryGetDamageable(targetId, out IDamageable target) &&
            target is Component targetComp &&
            targetComp.TryGetComponent(out IElevationProvider targetElevation))
        {
            return targetElevation.EffectiveBand;
        }

        if (source is Component sourceComp &&
            sourceComp.TryGetComponent(out IElevationProvider sourceElevation))
        {
            return sourceElevation.EffectiveBand;
        }

        return null;
    }

    private static DungeonPressurePhase? ResolveCurrentPressurePhase(EntityRegistry registry)
    {
        if (registry != null &&
            registry.TryGetDungeonInstabilitySink(out IDungeonInstabilitySink sink) &&
            sink is DungeonPressureController pressureController &&
            pressureController.TryGetPhase(out DungeonPressurePhase phase))
        {
            return phase;
        }

        return null;
    }

    private static void RecordEnemyDefeatContributions(
        PlayerMissionContributionLedger ledger,
        IMissionProgressDefeatSource source,
        string effectiveZoneId,
        bool isCompanionContribution,
        ElevationBand? enemyBand,
        DungeonPressurePhase? pressurePhase)
    {
        ledger.RecordContribution(
            ObjectiveFamily.EliminacionPvE,
            source.DefeatProgressAmount,
            source.TargetId,
            effectiveZoneId,
            isCompanionContribution: isCompanionContribution,
            elevationBand: enemyBand,
            pressurePhase: pressurePhase);

        var emittedTargets = new System.Collections.Generic.HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(source.TargetId) && emittedTargets.Add(source.TargetId))
        {
            ledger.RecordContribution(
                ObjectiveFamily.EliminacionEspecifica,
                source.DefeatProgressAmount,
                source.TargetId,
                effectiveZoneId,
                isCompanionContribution: isCompanionContribution,
                elevationBand: enemyBand,
                pressurePhase: pressurePhase);
        }

        var extraTargets = source.AdditionalTargetIds;
        if (extraTargets != null)
        {
            for (int i = 0; i < extraTargets.Count; i++)
            {
                string extraId = extraTargets[i];
                if (!string.IsNullOrEmpty(extraId) && emittedTargets.Add(extraId))
                {
                    ledger.RecordContribution(
                        ObjectiveFamily.EliminacionEspecifica,
                        source.DefeatProgressAmount,
                        extraId,
                        effectiveZoneId,
                        isCompanionContribution: isCompanionContribution,
                        elevationBand: enemyBand,
                        pressurePhase: pressurePhase);
                }
            }
        }
    }

    internal static string ResolveDefeatZoneId(IMissionProgressDefeatSource source)
    {
        if (source == null)
        {
            return string.Empty;
        }

        if (!string.IsNullOrEmpty(source.ZoneId))
        {
            return source.ZoneId;
        }

        if (source is Component sourceComponent &&
            RaidZoneTrigger.TryResolveZoneIdAt(sourceComponent.transform.position, out string spatialZoneId))
        {
            return spatialZoneId;
        }

        return string.Empty;
    }

    private void TryAwardCompanionDefeatProgress(
        NetworkRaidParticipant killer,
        PlayerCharacter killerAvatar,
        IMissionProgressDefeatSource source,
        string effectiveZoneId,
        ElevationBand? enemyBand,
        DungeonPressurePhase? pressurePhase)
    {
        if (Runner == null) return;
        var spawnManager = Runner.GetComponent<NetworkSpawnManager>();
        if (spawnManager == null || !spawnManager.TryGetRaidInitialAffiliations(out var affiliations)) return;

        if (!affiliations.TryGetTeam(killer.RaidParticipantId, out var teamId)) return;

        const float DuoProximityRadius = 35f;
        Vector2 killerPos = killerAvatar.transform.position;

        for (int i = 0; i < RaidSessionRules.MaxParticipants; i++)
        {
            if (!RaidParticipantId.TryCreate(i + 1, out var teammateId) || teammateId == killer.RaidParticipantId) continue;
            if (!affiliations.TryGetTeam(teammateId, out var candidateTeam) || candidateTeam != teamId) continue;

            if (spawnManager.TryGetRaidParticipant(teammateId, out var teammate) &&
                teammate.State == RaidParticipantState.Raiding &&
                teammate.TryResolveCurrentAvatar(out var avatarObj) &&
                avatarObj != null)
            {
                float distance = Vector2.Distance(killerPos, avatarObj.transform.position);
                if (distance <= DuoProximityRadius)
                {
                    var teammateLedger = teammate.GetComponent<PlayerMissionContributionLedger>();
                    if (teammateLedger != null)
                    {
                        RecordEnemyDefeatContributions(
                            teammateLedger,
                            source,
                            effectiveZoneId,
                            isCompanionContribution: true,
                            enemyBand,
                            pressurePhase);
                    }
                }
            }
        }
    }

    private void TryRecordFatalInstability(in DamageRequest request, in DamageResult result)
    {
        if (!HasStateAuthority || !result.IsApplied || !result.IsFatal || _registry == null)
        {
            return;
        }

        if (_registry.IsPlayerEntity(request.TargetId))
        {
            return;
        }

        if (!_registry.TryGetDamageable(request.TargetId, out IDamageable target) ||
            target is not EnemyCharacter enemy)
        {
            return;
        }

        if (_registry.TryGetDungeonInstabilitySink(out IDungeonInstabilitySink sink))
        {
            sink.TryRecordEnemyDefeat(enemy.CreatureTier, enemy.PopulationOrigin);
        }
    }
}
