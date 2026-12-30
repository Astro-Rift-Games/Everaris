using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

namespace Spawning
{
    /// <summary>
    /// Dedicated Post-MVP enemy toggle asset referenced from <see cref="FusionSessionLauncher"/>.
    /// Keeps <c>Systems.prefab._enemyPrefabs</c> strictly at the 7 MVP profiles while allowing
    /// explicit opt-in testing of Post-MVP enemies without mutating the MVP catalog.
    /// </summary>
    [CreateAssetMenu(fileName = "PostMvpEnemyConfig", menuName = "Grimhold/Spawning/Post-MVP Enemy Config")]
    public sealed class PostMvpEnemyConfig : ScriptableObject
    {
        [Header("Catacombs Bat (US-107 — GD-28 Post-MVP)")]
        [Tooltip("Disabled by default per Doc 10 §9.1. Enable only to allow Catacombs Bat in encounters, reactivations, and Collapse reinforcements.")]
        [SerializeField] private bool _enableCatacombsBat;

        [SerializeField] private NetworkPrefabRef _catacombsBatPrefab;

        [Header("Goblin Raider (US-106 — GD-28 Post-MVP)")]
        [Tooltip("Disabled by default per Doc 10 §9.1. Enable only to allow Goblin Raider in encounters, reactivations, and Collapse reinforcements.")]
        [SerializeField] private bool _enableGoblinRaider;

        [SerializeField] private NetworkPrefabRef _goblinRaiderPrefab;

        public bool EnableCatacombsBat => _enableCatacombsBat;
        public NetworkPrefabRef CatacombsBatPrefab => _catacombsBatPrefab;
        public bool EnableGoblinRaider => _enableGoblinRaider;
        public NetworkPrefabRef GoblinRaiderPrefab => _goblinRaiderPrefab;

        public PostMvpEnemyFlags ActiveFlags
        {
            get
            {
                PostMvpEnemyFlags flags = PostMvpEnemyFlags.None;
                if (_enableCatacombsBat && _catacombsBatPrefab.IsValid)
                {
                    flags |= PostMvpEnemyFlags.CatacombsBat;
                }

                if (_enableGoblinRaider && _goblinRaiderPrefab.IsValid)
                {
                    flags |= PostMvpEnemyFlags.GoblinRaider;
                }

                return flags;
            }
        }

        public NetworkPrefabRef[] ResolveEffectiveEnemyPrefabs(NetworkPrefabRef[] baseMvpPrefabs)
        {
            PostMvpEnemyFlags flags = ActiveFlags;
            if (flags == PostMvpEnemyFlags.None)
            {
                return baseMvpPrefabs ?? Array.Empty<NetworkPrefabRef>();
            }

            int baseCount = baseMvpPrefabs != null ? baseMvpPrefabs.Length : 0;
            var resolved = new List<NetworkPrefabRef>(baseCount + 2);
            if (baseMvpPrefabs != null)
            {
                for (int i = 0; i < baseMvpPrefabs.Length; i++)
                {
                    if (baseMvpPrefabs[i].IsValid)
                    {
                        resolved.Add(baseMvpPrefabs[i]);
                    }
                }
            }

            if ((flags & PostMvpEnemyFlags.CatacombsBat) != 0 && !resolved.Contains(_catacombsBatPrefab))
            {
                resolved.Add(_catacombsBatPrefab);
            }

            if ((flags & PostMvpEnemyFlags.GoblinRaider) != 0 && !resolved.Contains(_goblinRaiderPrefab))
            {
                resolved.Add(_goblinRaiderPrefab);
            }

            return resolved.ToArray();
        }
    }
}
