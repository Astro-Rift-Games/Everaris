using System.Collections.Generic;
using Fusion;
using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.CatacombsBat
{
    /// <summary>
    /// Runner-scoped swarm coordinator for Catacombs Bat (GD-28 §§2, 4, 5, 6, US-107):
    /// - Drives organic erratic Home Area patrol, target-conditioned pursuit, and cooldown harassment.
    /// - Applies soft peer separation and gentle player-center avoidance to preserve readability in swarms of up to 8.
    /// - Fires one-shot deterministic 0–0.5 s initial bite stagger upon passive target acquisition.
    /// - Shares detection alerts exclusively with other Catacombs Bats in the same EncounterIdValue on the same Runner
    ///   without forcing shared targets or overriding active targets.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CatacombsBatSwarmController : NetworkBehaviour, IEnemySteeringModifier, IEnemyTargetAcquisitionListener
    {
        private static readonly Dictionary<NetworkRunner, List<CatacombsBatSwarmController>> PeersByRunner =
            new Dictionary<NetworkRunner, List<CatacombsBatSwarmController>>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticRegistry()
        {
            PeersByRunner.Clear();
        }

        [SerializeField] private CatacombsBatConfig _config;

        private EnemyCharacter _character;
        private EnemyMovementAIController _movement;
        private EnemyCombatAIController _combat;
        private EntityElevationNetworkController _elevation;
        private uint _entitySeed;

        public CatacombsBatConfig Config => _config;

        private void Awake()
        {
            CacheDependencies();
        }

        public override void Spawned()
        {
            CacheDependencies();
            _entitySeed = Object != null && Object.IsValid ? Object.Id.Raw : unchecked((uint)GetHashCode());

            if (_movement != null && _config != null)
            {
                _movement.SetLostTargetSearchDurationForConfig(_config.InvestigationDurationSeconds);
            }

            if (HasStateAuthority && Runner != null)
            {
                RegisterPeer(Runner, this);
            }
        }

        public override void Despawned(NetworkRunner runner, bool hasState)
        {
            UnregisterPeer(runner, this);
        }

        private void OnDestroy()
        {
            if (Runner != null)
            {
                UnregisterPeer(Runner, this);
            }
        }

        public void OnTargetAcquiredFromPassive(EntityId targetId, Transform targetTransform, bool fromSharedAlert)
        {
            if (!HasStateAuthority || Runner == null || Object == null || !Object.IsValid)
            {
                return;
            }

            float minStagger = _config != null ? _config.InitialStaggerMinSeconds : CatacombsBatProfileRules.InitialStaggerMinSeconds;
            float maxStagger = _config != null ? _config.InitialStaggerMaxSeconds : CatacombsBatProfileRules.InitialStaggerMaxSeconds;
            float stagger = CatacombsBatFlightRules.ComputeInitialBiteStaggerSeconds(_entitySeed, (int)Runner.Tick, minStagger, maxStagger);
            _combat?.ApplyInitialAttackStaggerAuthoritative(stagger);

            if (!fromSharedAlert && _character != null && _character.EncounterIdValue > 0)
            {
                AlertSameEncounterPeers(targetId, targetTransform, _character.EncounterIdValue);
            }
        }

        public Vector2 ModifyMoveDirection(
            Vector2 baseDirection,
            bool isPatrolling,
            bool isPursuing,
            bool isReturningHome,
            bool isCooldownActive,
            bool hasTarget,
            Vector2 targetPosition,
            Vector2 homePosition,
            int currentTick)
        {
            float weaveFreq = _config != null ? _config.WeaveFrequency : 2.6f;
            float weaveAmp = _config != null ? _config.WeaveAmplitude : 0.55f;
            Vector2 selfPos = transform.position;
            Vector2 steering = baseDirection;

            if (isPatrolling)
            {
                float patrolRadius = _config != null ? _config.HomePatrolRadius : 3.2f;
                steering = CatacombsBatFlightRules.ComputeHomePatrolDirection(
                    selfPos, homePosition, patrolRadius, currentTick, _entitySeed, weaveFreq, weaveAmp);
            }
            else if (isPursuing && hasTarget)
            {
                float minHarass = _config != null ? _config.MinHarassRadius : 0.7f;
                float maxHarass = _config != null ? _config.MaxHarassRadius : 1.45f;
                steering = CatacombsBatFlightRules.ComputePursuitOrHarassmentDirection(
                    selfPos, targetPosition, baseDirection, isCooldownActive,
                    minHarass, maxHarass, weaveFreq, weaveAmp, currentTick, _entitySeed);
            }
            else if (!isReturningHome && steering.sqrMagnitude < 0.0001f)
            {
                return Vector2.zero;
            }

            Vector2 peerSep = ComputeBatPeerSeparation(selfPos);
            float avoidRadius = _config != null ? _config.PlayerAvoidanceRadius : 0.55f;
            float avoidStrength = _config != null ? _config.PlayerAvoidanceStrength : 0.9f;
            Vector2 antiOverlap = CatacombsBatFlightRules.ComputeSoftAntiOverlapVector(
                selfPos, targetPosition, hasTarget && isPursuing, !isCooldownActive,
                avoidRadius, avoidStrength, peerSep);

            Vector2 combined = steering + antiOverlap;
            return combined.sqrMagnitude > 0.0001f ? combined.normalized : steering;
        }

        private Vector2 ComputeBatPeerSeparation(Vector2 selfPos)
        {
            if (Runner == null || !PeersByRunner.TryGetValue(Runner, out List<CatacombsBatSwarmController> peers) || peers.Count <= 1)
            {
                return Vector2.zero;
            }

            float radius = _config != null ? _config.BatSeparationRadius : 0.85f;
            float strength = _config != null ? _config.BatSeparationStrength : 1.05f;
            if (radius <= 0f || strength <= 0f)
            {
                return Vector2.zero;
            }

            byte selfFloor = _elevation != null ? _elevation.FloorIndex : (byte)0;
            ElevationBand selfBand = _elevation != null ? _elevation.EffectiveBand : ElevationBand.Base;
            float radiusSqr = radius * radius;
            Vector2 sum = Vector2.zero;

            for (int i = 0; i < peers.Count; i++)
            {
                CatacombsBatSwarmController peer = peers[i];
                if (peer == null || peer == this || peer._character == null || !peer._character.IsAlive)
                {
                    continue;
                }

                if (peer._elevation != null &&
                    (peer._elevation.FloorIndex != selfFloor || peer._elevation.EffectiveBand != selfBand))
                {
                    continue;
                }

                Vector2 delta = selfPos - (Vector2)peer.transform.position;
                float sqr = delta.sqrMagnitude;
                if (sqr >= radiusSqr)
                {
                    continue;
                }

                if (sqr < 0.0001f)
                {
                    float fallbackAngle = ((_entitySeed & 0xFFu) / 255f) * Mathf.PI * 2f;
                    sum += new Vector2(Mathf.Cos(fallbackAngle), Mathf.Sin(fallbackAngle));
                }
                else
                {
                    float dist = Mathf.Sqrt(sqr);
                    sum += (delta / dist) * (1f - dist / radius);
                }
            }

            return sum * strength;
        }

        private void AlertSameEncounterPeers(EntityId targetId, Transform targetTransform, int encounterId)
        {
            if (Runner == null || !PeersByRunner.TryGetValue(Runner, out List<CatacombsBatSwarmController> peers))
            {
                return;
            }

            for (int i = 0; i < peers.Count; i++)
            {
                CatacombsBatSwarmController peer = peers[i];
                if (peer == null || peer == this || peer._character == null || !peer._character.IsAlive)
                {
                    continue;
                }

                if (peer._character.EncounterIdValue != encounterId)
                {
                    continue;
                }

                peer._movement?.TryReceiveEncounterAlertAuthoritative(targetId, targetTransform);
            }
        }

        private static void RegisterPeer(NetworkRunner runner, CatacombsBatSwarmController bat)
        {
            if (runner == null || bat == null) return;
            if (!PeersByRunner.TryGetValue(runner, out List<CatacombsBatSwarmController> list))
            {
                list = new List<CatacombsBatSwarmController>(8);
                PeersByRunner[runner] = list;
            }

            if (!list.Contains(bat))
            {
                list.Add(bat);
            }
        }

        private static void UnregisterPeer(NetworkRunner runner, CatacombsBatSwarmController bat)
        {
            if (runner == null || bat == null) return;
            if (PeersByRunner.TryGetValue(runner, out List<CatacombsBatSwarmController> list))
            {
                list.Remove(bat);
                if (list.Count == 0)
                {
                    PeersByRunner.Remove(runner);
                }
            }
        }

        private void CacheDependencies()
        {
            if (_character == null) _character = GetComponent<EnemyCharacter>();
            if (_movement == null) _movement = GetComponent<EnemyMovementAIController>();
            if (_combat == null) _combat = GetComponent<EnemyCombatAIController>();
            if (_elevation == null) _elevation = GetComponent<EntityElevationNetworkController>();
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            CacheDependencies();
        }
#endif
    }
}
