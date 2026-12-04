using System;
using Fusion.Photon.Realtime;
using UnityEngine;

/// <summary>
/// Builds the Photon app settings used by every session start. The settings are a copy of the global
/// Photon settings whose AppVersion carries <see cref="ContentFingerprint"/>, so builds with different
/// loot, ability or mission catalogs live in separate Photon virtual applications and never find or
/// join each other. See SessionLifecycleAndSpawning.md, "Build/content segregation".
/// </summary>
public static class SessionAppSettings
{
    /// <summary>Resources path of the configuration that references the shipped content catalogs.</summary>
    public const string ConfigurationResourcePath = "LocalProfilePersistenceConfiguration";

    /// <summary>"base-fingerprint", or the fingerprint alone when the base version is empty.</summary>
    public static string ComposeAppVersion(string baseVersion, string fingerprint)
    {
        if (string.IsNullOrEmpty(fingerprint))
        {
            throw new ArgumentException("A content fingerprint is required.", nameof(fingerprint));
        }

        return string.IsNullOrEmpty(baseVersion) ? fingerprint : $"{baseVersion}-{fingerprint}";
    }

    /// <summary>Returns a copy of <paramref name="source"/> with the fingerprinted AppVersion. The source is not mutated.</summary>
    public static FusionAppSettings WithContentVersion(FusionAppSettings source, string fingerprint)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));

        string appVersion = ComposeAppVersion(source.AppVersion, fingerprint);
        FusionAppSettings copy = source.GetCopy();
        copy.AppVersion = appVersion;
        return copy;
    }

    /// <summary>
    /// Builds the settings for one session start from the global Photon settings and the shipped
    /// catalogs. Fails with a logged error, never with unfingerprinted settings.
    /// </summary>
    public static bool TryCreate(UnityEngine.Object context, out FusionAppSettings settings)
    {
        settings = null;

        var configuration = Resources.Load<LocalProfilePersistenceConfiguration>(ConfigurationResourcePath);
        if (configuration == null)
        {
            Debug.LogError(
                $"[{nameof(SessionAppSettings)}] Cannot fingerprint content: Resources/{ConfigurationResourcePath} is missing.",
                context);
            return false;
        }

        PhotonAppSettings global = PhotonAppSettings.Global;
        return TryCreate(
            global != null ? global.AppSettings : null,
            configuration.LootCatalog,
            configuration.AbilityCatalog,
            configuration.MissionCatalog,
            context,
            out settings);
    }

    /// <summary>Builds the settings from explicit inputs; logs the fingerprint and AppVersion once on success.</summary>
    public static bool TryCreate(
        FusionAppSettings source,
        LootDefinitionCatalog lootCatalog,
        AbilityDefinitionCatalog abilityCatalog,
        MissionDefinitionCatalog missionCatalog,
        UnityEngine.Object context,
        out FusionAppSettings settings)
    {
        settings = null;

        if (source == null)
        {
            Debug.LogError($"[{nameof(SessionAppSettings)}] Cannot start a session: the global Photon app settings are missing.", context);
            return false;
        }

        string missing = lootCatalog == null ? "loot"
            : abilityCatalog == null ? "ability"
            : missionCatalog == null ? "mission"
            : null;
        if (missing != null)
        {
            Debug.LogError(
                $"[{nameof(SessionAppSettings)}] Cannot fingerprint content: the {missing} catalog reference is missing.",
                context);
            return false;
        }

        string fingerprint = ContentFingerprint.Compute(lootCatalog, abilityCatalog, missionCatalog);
        settings = WithContentVersion(source, fingerprint);
        Debug.Log(
            $"[{nameof(SessionAppSettings)}] Session content fingerprint={fingerprint} appVersion={settings.AppVersion}.",
            context);
        return true;
    }
}
