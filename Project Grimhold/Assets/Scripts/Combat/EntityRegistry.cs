using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Associative entity registry for a NetworkRunner.
/// Maps efficiently from EntityId to gameplay capabilities, and from Collider2D to EntityId
/// without incurring GetComponent calls in simulation loops.
/// </summary>
[DisallowMultipleComponent]
public sealed class EntityRegistry : MonoBehaviour
{
    private readonly Dictionary<EntityId, IDamageable> _entities = new();
    private readonly Dictionary<EntityId, ICharacter> _characters = new();
    private readonly Dictionary<EntityId, IInteractable> _interactables = new();
    private readonly Dictionary<EntityId, List<IInteractable>> _supplementalInteractables = new();
    private readonly Dictionary<EntityId, InteractionHandler> _interactionHandlers = new();
    private readonly Dictionary<EntityId, ILootReceiver> _lootReceivers = new();
    private readonly Dictionary<EntityId, LootSourceRegistration> _lootSources = new();
    private readonly Dictionary<EntityId, IExtractionZone> _extractionZones = new();
    private readonly Dictionary<EntityId, IExtractionParticipant> _extractionParticipants = new();
    private readonly Dictionary<EntityId, IExtractionProgressReceiver> _extractionProgressReceivers = new();
    private readonly Dictionary<EntityId, IExtractionProgressReader> _extractionProgressReaders = new();
    private readonly Dictionary<EntityId, ITeamExtractionProgress> _teamExtractionProgresses = new();
    private readonly Dictionary<EntityId, ITeamExtractionCoordinator> _teamExtractionCoordinators = new();
    private readonly Dictionary<EntityId, IExtractionProgressDefeatSource> _extractionProgressDefeatSources = new();
    private readonly Dictionary<EntityId, IMissionProgressDefeatSource> _missionProgressDefeatSources = new();
    private readonly Dictionary<EntityId, IMissionProgressInteractionSource> _missionProgressInteractionSources = new();
    private readonly Dictionary<EntityId, IKillExperienceSource> _killExperienceSources = new();
    private readonly Dictionary<EntityId, IExtractionSanctuary> _extractionSanctuaries = new();
    private readonly Dictionary<EntityId, ICombatContributionTracker> _combatContributionTrackers = new();
    private IDungeonInstabilitySink _dungeonInstabilitySink;
    private ICollapseRiftActivationSink _collapseRiftActivationSink;
    private readonly Dictionary<Collider2D, EntityId> _colliders = new();
    private readonly Dictionary<EntityId, DamageColliderRegistration> _damageColliderRegistrations = new();
    private readonly Dictionary<Collider2D, EntityId> _damageColliders = new();
    private readonly Dictionary<EntityId, IElevationProvider> _elevationProviders = new();
    private readonly NoisePerceptionRegistry _noiseRegistry = new();

    /// <summary>Runner-scoped authoritative gameplay noise ring buffer (Doc 24 §9.1, CA-11, TASK-359).</summary>
    public NoisePerceptionRegistry NoiseRegistry => _noiseRegistry;

    private void OnDestroy()
    {
        _noiseRegistry.Clear();
    }

    /// <summary>
    /// Clears runner-local capability registrations after its raid generation has closed.
    /// The owning runner is no longer eligible for gameplay spawns at this point.
    /// </summary>
    public void ClearForRaidClosure()
    {
        _entities.Clear();
        _characters.Clear();
        _interactables.Clear();
        _supplementalInteractables.Clear();
        _interactionHandlers.Clear();
        _lootReceivers.Clear();
        _lootSources.Clear();
        _extractionZones.Clear();
        _extractionParticipants.Clear();
        _extractionProgressReceivers.Clear();
        _extractionProgressReaders.Clear();
        _teamExtractionProgresses.Clear();
        _teamExtractionCoordinators.Clear();
        _extractionProgressDefeatSources.Clear();
        _missionProgressDefeatSources.Clear();
        _missionProgressInteractionSources.Clear();
        _killExperienceSources.Clear();
        _extractionSanctuaries.Clear();
        _combatContributionTrackers.Clear();
        _colliders.Clear();
        _damageColliderRegistrations.Clear();
        _damageColliders.Clear();
        _elevationProviders.Clear();
        _noiseRegistry.Clear();
        _dungeonInstabilitySink = null;
        _collapseRiftActivationSink = null;
    }

    private readonly struct DamageColliderRegistration
    {
        public IDamageable Damageable { get; }
        public Collider2D[] Colliders { get; }

        public DamageColliderRegistration(IDamageable damageable, Collider2D[] colliders)
        {
            Damageable = damageable;
            Colliders = colliders;
        }
    }

    private readonly struct LootSourceRegistration
    {
        public ILootExtractor Extractor { get; }
        public ILootQuantityReader QuantityReader { get; }
        public Collider2D[] Colliders { get; }

        public LootSourceRegistration(
            ILootExtractor extractor,
            ILootQuantityReader quantityReader,
            Collider2D[] colliders)
        {
            Extractor = extractor;
            QuantityReader = quantityReader;
            Colliders = colliders;
        }
    }

    /// <summary>
    /// Attempts to register an entity and its associated colliders.
    /// Backward-compatible wrapper for damageable-only registrations.
    /// </summary>
    public bool TryRegister(EntityId id, IDamageable damageable, IReadOnlyList<Collider2D> colliders)
    {
        return TryRegisterEntity(id, damageable, colliders);
    }

    /// <summary>
    /// Registers a damageable entity while explicitly identifying which of its colliders
    /// participate in damage detection. Other colliders remain mapped to the same entity
    /// for movement, interaction, and identity resolution.
    /// </summary>
    public bool TryRegisterDamageable(
        EntityId id,
        IDamageable damageable,
        IReadOnlyList<Collider2D> colliders,
        IReadOnlyList<Collider2D> damageColliders)
    {
        if (damageable == null || damageColliders == null || damageColliders.Count == 0)
        {
            return false;
        }

        if (_damageColliderRegistrations.TryGetValue(id, out DamageColliderRegistration existing))
        {
            if (!ReferenceEquals(existing.Damageable, damageable) ||
                !ContainsSameColliders(existing.Colliders, damageColliders))
            {
                return false;
            }

            return TryRegisterEntity(id, damageable, colliders);
        }

        var copiedDamageColliders = new Collider2D[damageColliders.Count];
        for (int i = 0; i < damageColliders.Count; i++)
        {
            Collider2D damageCollider = damageColliders[i];
            if (damageCollider == null ||
                !ContainsCollider(colliders, damageCollider) ||
                _damageColliders.ContainsKey(damageCollider))
            {
                return false;
            }

            for (int existingIndex = 0; existingIndex < i; existingIndex++)
            {
                if (copiedDamageColliders[existingIndex] == damageCollider)
                {
                    return false;
                }
            }

            copiedDamageColliders[i] = damageCollider;
        }

        if (!TryRegisterEntity(id, damageable, colliders))
        {
            return false;
        }

        _damageColliderRegistrations.Add(
            id,
            new DamageColliderRegistration(damageable, copiedDamageColliders));

        for (int i = 0; i < copiedDamageColliders.Length; i++)
        {
            _damageColliders.Add(copiedDamageColliders[i], id);
        }

        return true;
    }

    /// <summary>
    /// Removes an entity and its associated colliders from the registry.
    /// Backward-compatible wrapper for damageable-only unregistrations.
    /// </summary>
    public void Unregister(EntityId id, IReadOnlyList<Collider2D> colliders)
    {
        if (_entities.TryGetValue(id, out var damageable))
        {
            TryUnregisterEntity(id, damageable);
        }
    }

    /// <summary>
    /// Registers any IEntity (which might implement IDamageable, IInteractable, or both) and its colliders.
    /// </summary>
    public bool TryRegisterEntity(EntityId id, IEntity entity, IReadOnlyList<Collider2D> colliders)
    {
        if (entity == null)
        {
            return false;
        }

        if (id.Value == 0)
        {
            return false;
        }

        if (entity.Id != id)
        {
            return false;
        }

        if (entity is IDamageable damageableCandidate &&
            _entities.TryGetValue(id, out IDamageable existingDamageable) &&
            !ReferenceEquals(existingDamageable, damageableCandidate))
        {
            return false;
        }

        if (entity is IInteractable interactableCandidate &&
            _interactables.TryGetValue(id, out IInteractable existingInteractable) &&
            !ReferenceEquals(existingInteractable, interactableCandidate))
        {
            return false;
        }

        if (entity is ICharacter characterCandidate &&
            _characters.TryGetValue(id, out ICharacter existingCharacter) &&
            !ReferenceEquals(existingCharacter, characterCandidate))
        {
            return false;
        }

        if (entity is ILootReceiver receiverCandidate &&
            _lootReceivers.TryGetValue(id, out ILootReceiver existingReceiver) &&
            !ReferenceEquals(existingReceiver, receiverCandidate))
        {
            return false;
        }

        // Validate colliders are not registered to someone else
        if (colliders != null)
        {
            for (int i = 0; i < colliders.Count; i++)
            {
                Collider2D col = colliders[i];
                if (col != null && _colliders.TryGetValue(col, out var existingId) && existingId != id)
                {
                    return false;
                }
            }
        }

        // Register contracts
        if (entity is IDamageable damageable)
        {
            _entities[id] = damageable;
        }

        if (entity is IInteractable interactable)
        {
            _interactables[id] = interactable;
        }

        if (entity is ICharacter character)
        {
            _characters[id] = character;
        }

        if (entity is ILootReceiver lootReceiver)
        {
            _lootReceivers[id] = lootReceiver;
        }

        // Register colliders
        if (colliders != null)
        {
            for (int i = 0; i < colliders.Count; i++)
            {
                Collider2D col = colliders[i];
                if (col != null)
                {
                    _colliders[col] = id;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Unregisters only the capabilities owned by the expected entity instance.
    /// Collider mappings remain while another co-located capability uses the same ID.
    /// </summary>
    public bool TryUnregisterEntity(EntityId id, IEntity expectedEntity)
    {
        if (expectedEntity == null)
        {
            return false;
        }

        bool removedCapability = false;
        if (_entities.TryGetValue(id, out IDamageable damageable) && ReferenceEquals(damageable, expectedEntity))
        {
            _entities.Remove(id);
            RemoveDamageColliderRegistration(id, damageable);
            removedCapability = true;
        }

        if (_interactables.TryGetValue(id, out IInteractable interactable) && ReferenceEquals(interactable, expectedEntity))
        {
            _interactables.Remove(id);
            removedCapability = true;
        }

        if (_characters.TryGetValue(id, out ICharacter character) && ReferenceEquals(character, expectedEntity))
        {
            _characters.Remove(id);
            removedCapability = true;
        }

        if (_lootReceivers.TryGetValue(id, out ILootReceiver lootReceiver) && ReferenceEquals(lootReceiver, expectedEntity))
        {
            _lootReceivers.Remove(id);
            removedCapability = true;
        }

        if (!removedCapability)
        {
            return false;
        }

        if (HasRegisteredCapability(id))
        {
            return true;
        }

        RemoveColliderMappings(id);
        return true;
    }

    /// <summary>
    /// Attempts to retrieve a damageable entity by its EntityId.
    /// </summary>
    public bool TryGetDamageable(EntityId id, out IDamageable damageable)
    {
        return _entities.TryGetValue(id, out damageable);
    }

    /// <summary>
    /// Attempts to resolve the root Transform of the registered entity.
    /// Requires the entity's <see cref="IDamageable"/> implementation to be a
    /// <see cref="UnityEngine.MonoBehaviour"/> (true for all <see cref="CharacterBase"/> subclasses).
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when the entity is registered and its Transform is accessible.
    /// </returns>
    public bool TryGetTransform(EntityId id, out Transform transform)
    {
        transform = null;

        if (!_entities.TryGetValue(id, out IDamageable damageable))
        {
            return false;
        }

        if (damageable is MonoBehaviour mb)
        {
            transform = mb.transform;
            return transform != null;
        }

        return false;
    }

    /// <summary>
    /// Returns whether the registered entity for the given ID is a <see cref="PlayerCharacter"/>.
    /// Used by <see cref="DamageResolver"/> to restrict aggro alerts to player-sourced damage.
    /// </summary>
    public bool IsPlayerEntity(EntityId id)
    {
        return _entities.TryGetValue(id, out IDamageable damageable) &&
               damageable is PlayerCharacter;
    }

    /// <summary>
    /// Attempts to retrieve a feedback sink for the registered entity.
    /// Requires the entity's <see cref="IDamageable"/> implementation to be a
    /// <see cref="UnityEngine.MonoBehaviour"/> to search for the component.
    /// </summary>
    public bool TryGetFeedbackSink(EntityId id, out IResolvedDamageFeedbackSink sink)
    {
        sink = null;
        if (_entities.TryGetValue(id, out IDamageable damageable) &&
            damageable is MonoBehaviour mb)
        {
            sink = mb.GetComponent<IResolvedDamageFeedbackSink>();
            return sink != null;
        }

        return false;
    }

    /// <summary>
    /// Attempts to retrieve a character capability by its canonical entity identity.
    /// </summary>
    public bool TryGetCharacter(EntityId id, out ICharacter character)
    {
        return _characters.TryGetValue(id, out character);
    }

    /// <summary>
    /// Registers an extraction zone without changing collider or unrelated capability mappings.
    /// </summary>
    public bool TryRegisterExtractionZone(EntityId id, IExtractionZone zone)
    {
        return TryRegisterIndependentCapability(id, zone, _extractionZones);
    }

    /// <summary>
    /// Removes an extraction zone only when the expected instance still owns the registration.
    /// </summary>
    public bool TryUnregisterExtractionZone(EntityId id, IExtractionZone expectedZone)
    {
        return TryUnregisterIndependentCapability(id, expectedZone, _extractionZones);
    }

    /// <summary>
    /// Attempts to resolve an extraction zone by its canonical identity.
    /// </summary>
    public bool TryGetExtractionZone(EntityId id, out IExtractionZone zone)
    {
        return _extractionZones.TryGetValue(id, out zone);
    }

    /// <summary>
    /// Registers an extraction participant without changing collider or unrelated capability mappings.
    /// </summary>
    public bool TryRegisterExtractionParticipant(EntityId id, IExtractionParticipant participant)
    {
        return TryRegisterIndependentCapability(id, participant, _extractionParticipants);
    }

    /// <summary>
    /// Removes an extraction participant only when the expected instance still owns the registration.
    /// </summary>
    public bool TryUnregisterExtractionParticipant(EntityId id, IExtractionParticipant expectedParticipant)
    {
        return TryUnregisterIndependentCapability(id, expectedParticipant, _extractionParticipants);
    }

    /// <summary>
    /// Attempts to resolve an extraction participant by its canonical identity.
    /// </summary>
    public bool TryGetExtractionParticipant(EntityId id, out IExtractionParticipant participant)
    {
        return _extractionParticipants.TryGetValue(id, out participant);
    }

    public bool TryRegisterExtractionProgressReceiver(EntityId id, IExtractionProgressReceiver receiver)
    {
        return TryRegisterIndependentCapability(id, receiver, _extractionProgressReceivers);
    }

    public bool TryUnregisterExtractionProgressReceiver(EntityId id, IExtractionProgressReceiver expectedReceiver)
    {
        return TryUnregisterIsolatedCapability(id, expectedReceiver, _extractionProgressReceivers);
    }

    public bool TryGetExtractionProgressReceiver(EntityId id, out IExtractionProgressReceiver receiver)
    {
        return _extractionProgressReceivers.TryGetValue(id, out receiver);
    }

    /// <summary>Registers a read-only extraction progress capability independently.</summary>
    public bool TryRegisterExtractionProgressReader(EntityId id, IExtractionProgressReader reader)
    {
        return TryRegisterIndependentCapability(id, reader, _extractionProgressReaders);
    }

    /// <summary>Removes only the expected extraction progress reader instance.</summary>
    public bool TryUnregisterExtractionProgressReader(EntityId id, IExtractionProgressReader expectedReader)
    {
        return TryUnregisterIsolatedCapability(id, expectedReader, _extractionProgressReaders);
    }

    /// <summary>Attempts to resolve a read-only extraction progress capability.</summary>
    public bool TryGetExtractionProgressReader(EntityId id, out IExtractionProgressReader reader)
    {
        return _extractionProgressReaders.TryGetValue(id, out reader);
    }

    /// <summary>Registers an authoritative team extraction progress capability.</summary>
    public bool TryRegisterTeamExtractionProgress(EntityId id, ITeamExtractionProgress progress)
    {
        return TryRegisterIndependentCapability(id, progress, _teamExtractionProgresses);
    }

    /// <summary>Removes only the expected team extraction progress capability instance.</summary>
    public bool TryUnregisterTeamExtractionProgress(EntityId id, ITeamExtractionProgress expectedProgress)
    {
        return TryUnregisterIsolatedCapability(id, expectedProgress, _teamExtractionProgresses);
    }

    /// <summary>Attempts to resolve a team extraction progress capability by entity identity.</summary>
    public bool TryGetTeamExtractionProgress(EntityId id, out ITeamExtractionProgress progress)
    {
        return _teamExtractionProgresses.TryGetValue(id, out progress);
    }

    /// <summary>Attempts to resolve the runner's singleton team extraction progress capability.</summary>
    public bool TryGetTeamExtractionProgress(out ITeamExtractionProgress progress)
    {
        foreach (ITeamExtractionProgress candidate in _teamExtractionProgresses.Values)
        {
            if (candidate != null)
            {
                progress = candidate;
                return true;
            }
        }

        progress = null;
        return false;
    }

    /// <summary>Registers an authoritative team extraction coordinator capability.</summary>
    public bool TryRegisterTeamExtractionCoordinator(EntityId id, ITeamExtractionCoordinator coordinator)
    {
        return TryRegisterIndependentCapability(id, coordinator, _teamExtractionCoordinators);
    }

    /// <summary>Removes only the expected team extraction coordinator capability instance.</summary>
    public bool TryUnregisterTeamExtractionCoordinator(EntityId id, ITeamExtractionCoordinator expectedCoordinator)
    {
        return TryUnregisterIsolatedCapability(id, expectedCoordinator, _teamExtractionCoordinators);
    }

    /// <summary>Attempts to resolve a team extraction coordinator capability by entity identity.</summary>
    public bool TryGetTeamExtractionCoordinator(EntityId id, out ITeamExtractionCoordinator coordinator)
    {
        return _teamExtractionCoordinators.TryGetValue(id, out coordinator);
    }

    /// <summary>Attempts to resolve the runner's singleton team extraction coordinator capability.</summary>
    public bool TryGetTeamExtractionCoordinator(out ITeamExtractionCoordinator coordinator)
    {
        foreach (ITeamExtractionCoordinator candidate in _teamExtractionCoordinators.Values)
        {
            if (candidate != null)
            {
                coordinator = candidate;
                return true;
            }
        }

        coordinator = null;
        return false;
    }

    public bool TryRegisterExtractionProgressDefeatSource(EntityId id, IExtractionProgressDefeatSource source)
    {
        return TryRegisterIndependentCapability(id, source, _extractionProgressDefeatSources);
    }

    public bool TryUnregisterExtractionProgressDefeatSource(EntityId id, IExtractionProgressDefeatSource expectedSource)
    {
        return TryUnregisterIsolatedCapability(id, expectedSource, _extractionProgressDefeatSources);
    }

    public bool TryGetExtractionProgressDefeatSource(EntityId id, out IExtractionProgressDefeatSource source)
    {
        return _extractionProgressDefeatSources.TryGetValue(id, out source);
    }

    public bool TryRegisterMissionProgressDefeatSource(EntityId id, IMissionProgressDefeatSource source)
    {
        return TryRegisterIndependentCapability(id, source, _missionProgressDefeatSources);
    }

    public bool TryUnregisterMissionProgressDefeatSource(EntityId id, IMissionProgressDefeatSource expectedSource)
    {
        return TryUnregisterIsolatedCapability(id, expectedSource, _missionProgressDefeatSources);
    }

    public bool TryGetMissionProgressDefeatSource(EntityId id, out IMissionProgressDefeatSource source)
    {
        return _missionProgressDefeatSources.TryGetValue(id, out source);
    }

    /// <summary>Registers an independently configured one-shot Kill Experience source.</summary>
    public bool TryRegisterKillExperienceSource(EntityId id, IKillExperienceSource source)
    {
        return TryRegisterIndependentCapability(id, source, _killExperienceSources);
    }

    /// <summary>Removes only the expected Kill Experience source instance.</summary>
    public bool TryUnregisterKillExperienceSource(EntityId id, IKillExperienceSource expectedSource)
    {
        return TryUnregisterIndependentCapability(id, expectedSource, _killExperienceSources);
    }

    /// <summary>Attempts to resolve a Kill Experience source by canonical identity.</summary>
    public bool TryGetKillExperienceSource(EntityId id, out IKillExperienceSource source)
    {
        return _killExperienceSources.TryGetValue(id, out source);
    }

    public bool TryRegisterCombatContributionTracker(EntityId id, ICombatContributionTracker tracker)
    {
        return TryRegisterIndependentCapability(id, tracker, _combatContributionTrackers);
    }

    public bool TryUnregisterCombatContributionTracker(EntityId id, ICombatContributionTracker expectedTracker)
    {
        // The tracker registers no colliders, so it must not clear the co-located entity's collider
        // mappings when it happens to unregister last (player avatars despawn with it, TASK-246).
        return TryUnregisterIsolatedCapability(id, expectedTracker, _combatContributionTrackers);
    }

    public bool TryGetCombatContributionTracker(EntityId id, out ICombatContributionTracker tracker)
    {
        return _combatContributionTrackers.TryGetValue(id, out tracker);
    }

    /// <summary>Registers a sanctuary capability independently from other capabilities.</summary>
    public bool TryRegisterExtractionSanctuary(EntityId id, IExtractionSanctuary sanctuary)
    {
        return TryRegisterIndependentCapability(id, sanctuary, _extractionSanctuaries);
    }

    /// <summary>
    /// Removes only the expected sanctuary capability and releases collider mappings when
    /// no other capability remains under the same identity.
    /// </summary>
    public bool TryUnregisterExtractionSanctuary(EntityId id, IExtractionSanctuary expectedSanctuary)
    {
        return TryUnregisterIndependentCapability(id, expectedSanctuary, _extractionSanctuaries);
    }

    /// <summary>Attempts to resolve a sanctuary capability by canonical identity.</summary>
    public bool TryGetExtractionSanctuary(EntityId id, out IExtractionSanctuary sanctuary)
    {
        return _extractionSanctuaries.TryGetValue(id, out sanctuary);
    }

    /// <summary>
    /// Resuelve el santuario de extracción más cercano a la posición dada (Doc 14 UTL_RUNE_COMPASS).
    /// </summary>
    public bool TryGetNearestExtractionSanctuary(Vector2 fromPosition, out IExtractionSanctuary nearestSanctuary, out Vector2 sanctuaryPosition)
    {
        nearestSanctuary = null;
        sanctuaryPosition = default;
        float minSqrDistance = float.MaxValue;

        foreach (var kvp in _extractionSanctuaries)
        {
            IExtractionSanctuary candidate = kvp.Value;
            if (candidate is Component comp && comp != null)
            {
                Vector2 pos = comp.transform.position;
                float sqrDist = (pos - fromPosition).sqrMagnitude;
                if (sqrDist < minSqrDistance)
                {
                    minSqrDistance = sqrDist;
                    nearestSanctuary = candidate;
                    sanctuaryPosition = pos;
                }
            }
        }

        return nearestSanctuary != null;
    }

    /// <summary>
    /// Returns whether a collider is eligible for damage detection for its entity.
    /// Entities without an explicit damage-collider registration retain legacy behavior
    /// in which every registered collider is eligible.
    /// </summary>
    public bool IsDamageCollider(EntityId id, Collider2D collider)
    {
        if (collider == null)
        {
            return false;
        }

        if (!_damageColliderRegistrations.ContainsKey(id))
        {
            return true;
        }

        return _damageColliders.TryGetValue(collider, out EntityId registeredId) && registeredId == id;
    }

    /// <summary>
    /// Registers an additional interactable for an entity whose primary interactable slot is already
    /// owned by another capability (for example a player avatar that is also a corpse loot container).
    /// The primary slot and every collider mapping stay untouched.
    /// </summary>
    public bool TryRegisterSupplementalInteractable(EntityId id, IInteractable interactable)
    {
        if (interactable == null || id.Value == 0 || interactable.Id != id)
        {
            return false;
        }

        if (!_supplementalInteractables.TryGetValue(id, out List<IInteractable> list))
        {
            list = new List<IInteractable>();
            _supplementalInteractables.Add(id, list);
        }

        if (!list.Contains(interactable))
        {
            list.Add(interactable);
        }

        return true;
    }

    /// <summary>
    /// Removes a supplemental interactable only when the expected instance still owns it.
    /// </summary>
    public bool TryUnregisterSupplementalInteractable(EntityId id, IInteractable expectedInteractable)
    {
        if (expectedInteractable == null ||
            !_supplementalInteractables.TryGetValue(id, out List<IInteractable> list) ||
            !list.Remove(expectedInteractable))
        {
            return false;
        }

        if (list.Count == 0)
        {
            _supplementalInteractables.Remove(id);
        }

        return true;
    }

    /// <summary>
    /// Resolves what the interaction pipeline should use for an entity: the primary interactable when
    /// there are no supplemental ones, otherwise one handler that tries the primary first and then each
    /// supplemental interactable in registration order. Presenters that need the concrete primary
    /// capability keep using <see cref="TryGetInteractable"/>.
    /// </summary>
    public bool TryGetInteractionHandler(EntityId id, out IInteractable handler)
    {
        if (!_supplementalInteractables.ContainsKey(id))
        {
            return _interactables.TryGetValue(id, out handler);
        }

        if (!_interactionHandlers.TryGetValue(id, out InteractionHandler cached))
        {
            cached = new InteractionHandler(this, id);
            _interactionHandlers.Add(id, cached);
        }

        handler = cached;
        return true;
    }

    private sealed class InteractionHandler : IInteractable
    {
        private readonly EntityRegistry _registry;

        public InteractionHandler(EntityRegistry registry, EntityId id)
        {
            _registry = registry;
            Id = id;
        }

        public EntityId Id { get; }

        public bool CanInteract(in InteractionRequest request)
        {
            return TrySelect(request, out _);
        }

        public InteractionResult Interact(in InteractionRequest request)
        {
            return TrySelect(request, out IInteractable selected)
                ? selected.Interact(request)
                : InteractionResult.Rejected(InteractionFailureReason.TargetUnavailable);
        }

        private bool TrySelect(in InteractionRequest request, out IInteractable selected)
        {
            if (_registry._interactables.TryGetValue(Id, out IInteractable primary) &&
                primary.CanInteract(request))
            {
                selected = primary;
                return true;
            }

            if (_registry._supplementalInteractables.TryGetValue(Id, out List<IInteractable> supplementals))
            {
                for (int i = 0; i < supplementals.Count; i++)
                {
                    if (supplementals[i].CanInteract(request))
                    {
                        selected = supplementals[i];
                        return true;
                    }
                }
            }

            selected = null;
            return false;
        }
    }

    /// <summary>
    /// Attempts to retrieve an interactable entity by its EntityId.
    /// </summary>
    public bool TryGetInteractable(EntityId id, out IInteractable interactable)
    {
        return _interactables.TryGetValue(id, out interactable);
    }

    /// <summary>
    /// Registers only an interactable capability for an existing or future entity ID.
    /// Collider ownership and every other capability remain unchanged.
    /// </summary>
    public bool TryRegisterInteractable(EntityId id, IInteractable interactable)
    {
        if (interactable == null || id.Value == 0 || interactable.Id != id)
        {
            return false;
        }

        if (_interactables.TryGetValue(id, out IInteractable existing))
        {
            return ReferenceEquals(existing, interactable);
        }

        _interactables.Add(id, interactable);
        return true;
    }

    /// <summary>
    /// Removes only the interactable capability owned by the expected instance.
    /// Loot-source registration and collider mappings are not modified.
    /// </summary>
    public bool TryUnregisterInteractable(EntityId id, IInteractable expectedInteractable)
    {
        if (expectedInteractable == null || id.Value == 0 ||
            !_interactables.TryGetValue(id, out IInteractable existing) ||
            !ReferenceEquals(existing, expectedInteractable))
        {
            return false;
        }

        _interactables.Remove(id);
        if (!HasRegisteredCapability(id))
        {
            RemoveColliderMappings(id);
        }

        return true;
    }

    /// <summary>
    /// Attempts to retrieve a loot receiver entity by its EntityId.
    /// </summary>
    public bool TryGetLootReceiver(EntityId id, out ILootReceiver lootReceiver)
    {
        return _lootReceivers.TryGetValue(id, out lootReceiver);
    }

    /// <summary>
    /// Registers a loot receiver mapping separate from other entities' contracts.
    /// </summary>
    public bool TryRegisterLootReceiver(EntityId id, ILootReceiver receiver)
    {
        if (receiver == null || id.Value == 0 || receiver.Id != id)
        {
            return false;
        }

        if (_lootReceivers.TryGetValue(id, out var existing))
        {
            if (existing == receiver)
            {
                return true; // Idempotent on same instance
            }
            return false; // Rejects conflicts
        }

        _lootReceivers[id] = receiver;
        return true;
    }

    /// <summary>
    /// Unregisters a loot receiver mapping safely without removing other capacities.
    /// </summary>
    public bool TryUnregisterLootReceiver(EntityId id, ILootReceiver expectedReceiver)
    {
        if (expectedReceiver == null || id.Value == 0)
        {
            return false;
        }

        if (_lootReceivers.TryGetValue(id, out var existing))
        {
            if (existing == expectedReceiver)
            {
                _lootReceivers.Remove(id);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Atomically registers a loot source's extraction, quantity and collider capabilities.
    /// All conflicts are checked before any registry map is changed.
    /// </summary>
    public bool TryRegisterLootSource(
        EntityId id,
        ILootExtractor extractor,
        ILootQuantityReader quantityReader,
        IReadOnlyList<Collider2D> colliders)
    {
        if (id.Value == 0 || extractor == null || quantityReader == null ||
            extractor.Id != id || quantityReader.Id != id)
        {
            return false;
        }

        if (_lootSources.TryGetValue(id, out LootSourceRegistration existing))
        {
            return ReferenceEquals(existing.Extractor, extractor) &&
                ReferenceEquals(existing.QuantityReader, quantityReader);
        }

        int colliderCount = colliders?.Count ?? 0;
        var copiedColliders = new Collider2D[colliderCount];
        for (int i = 0; i < colliderCount; i++)
        {
            Collider2D collider = colliders[i];
            copiedColliders[i] = collider;
            if (collider != null && _colliders.TryGetValue(collider, out EntityId existingId) && existingId != id)
            {
                return false;
            }
        }

        // Mutation starts only after every capability and collider has passed validation.
        _lootSources.Add(id, new LootSourceRegistration(extractor, quantityReader, copiedColliders));
        for (int i = 0; i < copiedColliders.Length; i++)
        {
            if (copiedColliders[i] != null)
            {
                _colliders[copiedColliders[i]] = id;
            }
        }

        return true;
    }

    /// <summary>
    /// Removes a grouped loot source only when both expected capability instances match.
    /// </summary>
    public bool TryUnregisterLootSource(
        EntityId id,
        ILootExtractor expectedExtractor,
        ILootQuantityReader expectedQuantityReader)
    {
        if (!_lootSources.TryGetValue(id, out LootSourceRegistration existing) ||
            !ReferenceEquals(existing.Extractor, expectedExtractor) ||
            !ReferenceEquals(existing.QuantityReader, expectedQuantityReader))
        {
            return false;
        }

        _lootSources.Remove(id);
        for (int i = 0; i < existing.Colliders.Length; i++)
        {
            Collider2D collider = existing.Colliders[i];
            if (collider != null && _colliders.TryGetValue(collider, out EntityId mappedId) && mappedId == id)
            {
                _colliders.Remove(collider);
            }
        }

        return true;
    }

    private bool HasRegisteredCapability(EntityId id)
    {
        return _entities.ContainsKey(id) ||
            _characters.ContainsKey(id) ||
            _interactables.ContainsKey(id) ||
            _lootReceivers.ContainsKey(id) ||
            _lootSources.ContainsKey(id) ||
            _extractionZones.ContainsKey(id) ||
            _extractionParticipants.ContainsKey(id) ||
            _extractionProgressReceivers.ContainsKey(id) ||
            _extractionProgressReaders.ContainsKey(id) ||
            _teamExtractionProgresses.ContainsKey(id) ||
            _extractionProgressDefeatSources.ContainsKey(id) ||
            _missionProgressDefeatSources.ContainsKey(id) ||
            _killExperienceSources.ContainsKey(id) ||
            _extractionSanctuaries.ContainsKey(id) ||
            _combatContributionTrackers.ContainsKey(id);
    }

    private static bool TryRegisterIndependentCapability<TCapability>(
        EntityId id,
        TCapability capability,
        Dictionary<EntityId, TCapability> registrations)
        where TCapability : class, IEntity
    {
        if (capability == null || id.Value == 0 || capability.Id != id)
        {
            return false;
        }

        if (registrations.TryGetValue(id, out TCapability existing))
        {
            return ReferenceEquals(existing, capability);
        }

        registrations.Add(id, capability);
        return true;
    }

    private bool TryUnregisterIndependentCapability<TCapability>(
        EntityId id,
        TCapability expectedCapability,
        Dictionary<EntityId, TCapability> registrations)
        where TCapability : class, IEntity
    {
        if (expectedCapability == null || id.Value == 0 ||
            !registrations.TryGetValue(id, out TCapability existing) ||
            !ReferenceEquals(existing, expectedCapability))
        {
            return false;
        }

        registrations.Remove(id);
        if (!HasRegisteredCapability(id))
        {
            RemoveColliderMappings(id);
        }

        return true;
    }

    private static bool TryUnregisterIsolatedCapability<TCapability>(
        EntityId id,
        TCapability expectedCapability,
        Dictionary<EntityId, TCapability> registrations)
        where TCapability : class, IEntity
    {
        if (expectedCapability == null || id.Value == 0 ||
            !registrations.TryGetValue(id, out TCapability existing) ||
            !ReferenceEquals(existing, expectedCapability))
        {
            return false;
        }

        registrations.Remove(id);
        return true;
    }

    private void RemoveColliderMappings(EntityId id)
    {
        var keysToRemove = new List<Collider2D>();
        foreach (KeyValuePair<Collider2D, EntityId> pair in _colliders)
        {
            if (pair.Value == id)
            {
                keysToRemove.Add(pair.Key);
            }
        }

        for (int i = 0; i < keysToRemove.Count; i++)
        {
            _colliders.Remove(keysToRemove[i]);
        }
    }

    private void RemoveDamageColliderRegistration(EntityId id, IDamageable expectedDamageable)
    {
        if (!_damageColliderRegistrations.TryGetValue(id, out DamageColliderRegistration registration) ||
            !ReferenceEquals(registration.Damageable, expectedDamageable))
        {
            return;
        }

        _damageColliderRegistrations.Remove(id);
        for (int i = 0; i < registration.Colliders.Length; i++)
        {
            Collider2D collider = registration.Colliders[i];
            if (collider != null &&
                _damageColliders.TryGetValue(collider, out EntityId registeredId) &&
                registeredId == id)
            {
                _damageColliders.Remove(collider);
            }
        }
    }

    private static bool ContainsCollider(IReadOnlyList<Collider2D> colliders, Collider2D expected)
    {
        if (colliders == null)
        {
            return false;
        }

        for (int i = 0; i < colliders.Count; i++)
        {
            if (colliders[i] == expected)
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsSameColliders(
        IReadOnlyList<Collider2D> existing,
        IReadOnlyList<Collider2D> requested)
    {
        if (existing == null || requested == null || existing.Count != requested.Count)
        {
            return false;
        }

        for (int i = 0; i < existing.Count; i++)
        {
            if (!ContainsCollider(requested, existing[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Resolves both capabilities that comprise a registered loot source.
    /// </summary>
    public bool TryGetLootSource(
        EntityId id,
        out ILootExtractor extractor,
        out ILootQuantityReader quantityReader)
    {
        if (_lootSources.TryGetValue(id, out LootSourceRegistration registration))
        {
            extractor = registration.Extractor;
            quantityReader = registration.QuantityReader;
            return true;
        }

        extractor = null;
        quantityReader = null;
        return false;
    }

    public bool TryGetEntityId(Collider2D collider, out EntityId id)
    {
        id = default;
        if (collider == null)
        {
            return false;
        }
        return _colliders.TryGetValue(collider, out id);
    }

    public bool TryRegisterMissionProgressInteractionSource(EntityId id, IMissionProgressInteractionSource source)
    {
        if (id.Value == 0 || source == null || _missionProgressInteractionSources.ContainsKey(id))
            return false;
        _missionProgressInteractionSources.Add(id, source);
        return true;
    }

    public bool TryUnregisterMissionProgressInteractionSource(EntityId id, IMissionProgressInteractionSource source)
    {
        if (id.Value == 0 || source == null)
            return false;

        if (_missionProgressInteractionSources.TryGetValue(id, out var existing) && existing == source)
        {
            _missionProgressInteractionSources.Remove(id);
            return true;
        }

        return false;
    }

    public bool TryGetMissionProgressInteractionSource(EntityId id, out IMissionProgressInteractionSource source)
    {
        return _missionProgressInteractionSources.TryGetValue(id, out source);
    }

    public bool TryRegisterDungeonInstabilitySink(IDungeonInstabilitySink sink)
    {
        if (sink == null) return false;
        _dungeonInstabilitySink = sink;
        return true;
    }

    public bool TryUnregisterDungeonInstabilitySink(IDungeonInstabilitySink expectedSink)
    {
        if (_dungeonInstabilitySink != expectedSink) return false;
        _dungeonInstabilitySink = null;
        return true;
    }

    public bool TryGetDungeonInstabilitySink(out IDungeonInstabilitySink sink)
    {
        sink = _dungeonInstabilitySink;
        return sink != null;
    }

    public bool TryRegisterCollapseRiftActivationSink(ICollapseRiftActivationSink sink)
    {
        if (sink == null) return false;
        _collapseRiftActivationSink = sink;
        return true;
    }

    public bool TryUnregisterCollapseRiftActivationSink(ICollapseRiftActivationSink expectedSink)
    {
        if (_collapseRiftActivationSink != expectedSink) return false;
        _collapseRiftActivationSink = null;
        return true;
    }

    public bool TryGetCollapseRiftActivationSink(out ICollapseRiftActivationSink sink)
    {
        sink = _collapseRiftActivationSink;
        return sink != null;
    }

    public void RegisterElevationProvider(EntityId id, IElevationProvider provider)
    {
        if (id.Value == 0 || provider == null)
        {
            return;
        }

        _elevationProviders[id] = provider;
    }

    public void UnregisterElevationProvider(EntityId id, IElevationProvider provider)
    {
        if (id.Value == 0 || provider == null)
        {
            return;
        }

        if (_elevationProviders.TryGetValue(id, out IElevationProvider existing) && ReferenceEquals(existing, provider))
        {
            _elevationProviders.Remove(id);
        }
    }

    public IReadOnlyCollection<ICharacter> Characters => _characters.Values;
    public IReadOnlyDictionary<EntityId, IElevationProvider> ElevationProviders => _elevationProviders;

    public bool TryGetElevationProvider(EntityId id, out IElevationProvider provider)
    {
        return _elevationProviders.TryGetValue(id, out provider);
    }

    public SpatialIdentity ResolveSpatialIdentityOrDefault(EntityId id, Vector2 fallbackPosition)
    {
        if (id.Value != 0 && _elevationProviders.TryGetValue(id, out IElevationProvider provider) && provider != null)
        {
            return provider.SpatialIdentity;
        }

        return SpatialIdentity.DefaultBase(fallbackPosition);
    }
}
