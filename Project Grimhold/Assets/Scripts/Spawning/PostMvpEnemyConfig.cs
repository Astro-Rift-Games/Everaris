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

        public bool EnableCatacombsBat => _enableCatacombsBat;
        public NetworkPrefabRef CatacombsBatPrefab => _catacombsBatPrefab;

        public PostMvpEnemyFlags ActiveFlags
        {
            get
            {
                PostMvpEnemyFlags flags = PostMvpEnemyFlags.None;
                if (_enableCatacombsBat && _catacombsBatPrefab.IsValid)
                {
                    flags |= PostMvpEnemyFlags.CatacombsBat;
                }

                return flags;
            }
        }

        public NetworkPrefabRef[] ResolveEffectiveEnemyPrefabs(NetworkPrefabRef[] baseMvpPrefabs)
        {
            int baseCount = baseMvpPrefabs != null ? baseMvpPrefabs.Length : 0;
            if ((ActiveFlags & PostMvpEnemyFlags.CatacombsBat) == 0)
            {
                return baseMvpPrefabs ?? Array.Empty<NetworkPrefabRef>();
            }

            var resolved = new List<NetworkPrefabRef>(baseCount + 1);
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

            bool alreadyPresent = false;
            for (int i = 0; i < resolved.Count; i++)
            {
                if (resolved[i] == _catacombsBatPrefab)
                {
                    alreadyPresent = true;
                    break;
                }
            }

            if (!alreadyPresent)
            {
                resolved.Add(_catacombsBatPrefab);
            }

            return resolved.ToArray();
        }
    }
}
