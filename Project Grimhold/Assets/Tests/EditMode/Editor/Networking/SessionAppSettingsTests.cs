#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Fusion;
using Fusion.Photon.Realtime;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using LogType = UnityEngine.LogType;
using Object = UnityEngine.Object;

public sealed class SessionAppSettingsTests
{
    private const string BuildVersion = "1.4";

    private ContentCatalogFixture _catalogs;
    private GameObject _sceneManagerObject;
    private NetworkSceneManagerDefault _sceneManager;
    private PooledNetworkObjectProvider _objectProvider;

    [SetUp]
    public void SetUp()
    {
        _catalogs = new ContentCatalogFixture(
            new[] { "RES_WITHERED_BONE", "CON_HEALTH_POTION" },
            new[] { "charge", "trap" },
            new[] { "mission_a", "mission_b" });
        _sceneManagerObject = new GameObject("SessionAppSettingsTests.SceneManager");
        _sceneManager = _sceneManagerObject.AddComponent<NetworkSceneManagerDefault>();
        _objectProvider = _sceneManagerObject.AddComponent<PooledNetworkObjectProvider>();
    }

    [TearDown]
    public void TearDown()
    {
        _catalogs.Dispose();
        Object.DestroyImmediate(_sceneManagerObject);
    }

    private static FusionAppSettings CreateSource(string appVersion)
    {
        var source = new FusionAppSettings
        {
            AppIdFusion = "fusion-app-id",
            AppIdRealtime = "realtime-app-id",
            AppIdVoice = "voice-app-id",
            AppVersion = appVersion,
            FixedRegion = "sa",
            Server = "name-server.example",
            Port = 5058,
            ProxyServer = "proxy.example",
            UseNameServer = false,
            EnableProtocolFallback = false,
            EnableLobbyStatistics = true,
            encryptionMode = (Photon.Realtime.EncryptionMode)1,
            emptyRoomTtl = 4321,
        };
        return source;
    }

    private static Dictionary<string, object> Snapshot(FusionAppSettings settings)
    {
        var values = new Dictionary<string, object>();
        foreach (FieldInfo field in typeof(FusionAppSettings).GetFields(BindingFlags.Instance | BindingFlags.Public))
        {
            values[field.Name] = field.GetValue(settings);
        }

        return values;
    }

    private FusionAppSettings CreateFingerprintedSettings(out string expectedAppVersion)
    {
        FusionAppSettings source = CreateSource(BuildVersion);
        Assert.That(
            SessionAppSettings.TryCreate(source, _catalogs.Loot, _catalogs.Ability, _catalogs.Mission, null,
                out FusionAppSettings settings),
            Is.True);
        expectedAppVersion = $"{BuildVersion}-{_catalogs.Fingerprint()}";
        return settings;
    }

    [TestCase(null, "0123456789abcdef", "0123456789abcdef")]
    [TestCase("", "0123456789abcdef", "0123456789abcdef")]
    [TestCase("1.0", "0123456789abcdef", "1.0-0123456789abcdef")]
    public void ComposeAppVersion_AppendsFingerprintToTheOptionalBase(string baseVersion, string fingerprint, string expected)
    {
        Assert.That(SessionAppSettings.ComposeAppVersion(baseVersion, fingerprint), Is.EqualTo(expected));
    }

    [Test]
    public void ComposeAppVersion_RejectsAnEmptyFingerprint()
    {
        Assert.Throws<ArgumentException>(() => SessionAppSettings.ComposeAppVersion("1.0", string.Empty));
        Assert.Throws<ArgumentException>(() => SessionAppSettings.ComposeAppVersion("1.0", null));
    }

    [Test]
    public void WithContentVersion_KeepsEverySettingExceptAppVersionAndLeavesTheSourceUntouched()
    {
        FusionAppSettings source = CreateSource(BuildVersion);
        Dictionary<string, object> before = Snapshot(source);

        FusionAppSettings result = SessionAppSettings.WithContentVersion(source, "0123456789abcdef");

        Assert.That(result, Is.Not.SameAs(source));
        Assert.That(result.AppVersion, Is.EqualTo($"{BuildVersion}-0123456789abcdef"));
        Dictionary<string, object> after = Snapshot(result);
        foreach (KeyValuePair<string, object> field in before)
        {
            if (field.Key == nameof(FusionAppSettings.AppVersion))
            {
                continue;
            }

            Assert.That(after[field.Key], Is.EqualTo(field.Value), $"{field.Key} must be copied unchanged.");
        }

        Assert.That(Snapshot(source), Is.EqualTo(before), "The source settings must not be mutated in place.");
        Assert.That(source.AppVersion, Is.EqualTo(BuildVersion));
    }

    [Test]
    public void WithContentVersion_UsesTheFingerprintAloneWhenTheSourceHasNoVersion()
    {
        FusionAppSettings result = SessionAppSettings.WithContentVersion(CreateSource(string.Empty), "0123456789abcdef");

        Assert.That(result.AppVersion, Is.EqualTo("0123456789abcdef"));
    }

    [Test]
    public void TryCreate_BuildsTheFingerprintedVersionFromTheCatalogsAndLogsFingerprintAndAppVersion()
    {
        string fingerprint = _catalogs.Fingerprint();
        LogAssert.Expect(
            LogType.Log,
            new System.Text.RegularExpressions.Regex(
                $@"\[SessionAppSettings\].*fingerprint={fingerprint}.*appVersion={BuildVersion}-{fingerprint}"));

        FusionAppSettings settings = CreateFingerprintedSettings(out string expected);

        Assert.That(settings.AppVersion, Is.EqualTo(expected));
        Assert.That(settings.AppIdFusion, Is.EqualTo("fusion-app-id"));
        Assert.That(settings.FixedRegion, Is.EqualTo("sa"));
    }

    [TestCase("loot")]
    [TestCase("ability")]
    [TestCase("mission")]
    public void TryCreate_FailsClearlyWhenACatalogIsMissing(string missing)
    {
        LogAssert.Expect(
            LogType.Error,
            new System.Text.RegularExpressions.Regex($@"\[SessionAppSettings\].*{missing} catalog"));

        bool created = SessionAppSettings.TryCreate(
            CreateSource(BuildVersion),
            missing == "loot" ? null : _catalogs.Loot,
            missing == "ability" ? null : _catalogs.Ability,
            missing == "mission" ? null : _catalogs.Mission,
            null,
            out FusionAppSettings settings);

        Assert.That(created, Is.False);
        Assert.That(settings, Is.Null, "No silent fallback to unfingerprinted settings.");
    }

    [Test]
    public void TryCreate_FailsClearlyWhenTheBaseSettingsAreMissing()
    {
        LogAssert.Expect(
            LogType.Error,
            new System.Text.RegularExpressions.Regex(@"\[SessionAppSettings\].*Photon app settings"));

        bool created = SessionAppSettings.TryCreate(
            null, _catalogs.Loot, _catalogs.Ability, _catalogs.Mission, null, out FusionAppSettings settings);

        Assert.That(created, Is.False);
        Assert.That(settings, Is.Null);
    }

    [Test]
    public void TryCreate_WithProjectConfiguration_FingerprintsTheShippedCatalogsWithoutMutatingTheGlobalAsset()
    {
        FusionAppSettings global = PhotonAppSettings.Global.AppSettings;
        Dictionary<string, object> globalBefore = Snapshot(global);
        var configuration = Resources.Load<LocalProfilePersistenceConfiguration>(
            SessionAppSettings.ConfigurationResourcePath);
        Assert.That(configuration, Is.Not.Null);
        string fingerprint = ContentFingerprint.Compute(
            configuration.LootCatalog, configuration.AbilityCatalog, configuration.MissionCatalog);
        LogAssert.Expect(LogType.Log, new System.Text.RegularExpressions.Regex($"fingerprint={fingerprint}"));

        Assert.That(SessionAppSettings.TryCreate(null, out FusionAppSettings settings), Is.True);

        Assert.That(settings.AppVersion, Is.EqualTo(SessionAppSettings.ComposeAppVersion(global.AppVersion, fingerprint)));
        Assert.That(settings.AppIdFusion, Is.EqualTo(global.AppIdFusion));
        Assert.That(Snapshot(global), Is.EqualTo(globalBefore), "PhotonAppSettings.Global must not be mutated.");
    }

    [Test]
    public void HubStartArgs_CarryTheFingerprintedAppVersion()
    {
        FusionAppSettings settings = CreateFingerprintedSettings(out string expected);
        var scene = new NetworkSceneInfo();
        scene.AddSceneRef(SceneRef.FromIndex(2), LoadSceneMode.Single);
        byte[] token = { 1, 2, 3 };

        StartGameArgs args = HubSessionLauncher.BuildStartGameArgs(scene, _sceneManager, token, settings);

        Assert.That(args.CustomPhotonAppSettings, Is.SameAs(settings));
        Assert.That(args.CustomPhotonAppSettings.AppVersion, Is.EqualTo(expected));
        Assert.That(args.GameMode, Is.EqualTo(GameMode.Shared));
        Assert.That(args.SessionName, Is.EqualTo(HubSessionLauncher.LobbyTownSessionName));
        Assert.That(args.PlayerCount, Is.EqualTo(RaidSessionRules.MaxParticipants));
        Assert.That(args.ConnectionToken, Is.SameAs(token));
        Assert.That(args.SceneManager, Is.SameAs(_sceneManager));
        Assert.That(args.Scene, Is.EqualTo((NetworkSceneInfo?)scene));
    }

    [Test]
    public void RaidHostStartArgs_CarryTheFingerprintedAppVersionAndStayClosedAndHidden()
    {
        FusionAppSettings settings = CreateFingerprintedSettings(out string expected);
        byte[] token = { 4, 5 };

        StartGameArgs args = FusionSessionLauncher.BuildSessionStartGameArgs(
            GameMode.Host, "RAID-123456", token, _sceneManager, _objectProvider, 3, settings);

        Assert.That(args.ObjectProvider, Is.SameAs(_objectProvider));
        Assert.That(args.CustomPhotonAppSettings.AppVersion, Is.EqualTo(expected));
        Assert.That(args.CustomPhotonAppSettings, Is.SameAs(settings));
        Assert.That(args.GameMode, Is.EqualTo(GameMode.Host));
        Assert.That(args.SessionName, Is.EqualTo("RAID-123456"));
        Assert.That(args.PlayerCount, Is.EqualTo(FusionSessionLauncher.RaidPlayerCapacity));
        Assert.That(args.ConnectionToken, Is.SameAs(token));
        Assert.That(args.SceneManager, Is.SameAs(_sceneManager));
        Assert.That(args.Scene.HasValue, Is.True);
        Assert.That(args.Scene.Value.Scenes[0].AsIndex, Is.EqualTo(3));
        Assert.That(args.IsOpen, Is.False);
        Assert.That(args.IsVisible, Is.False);
        Assert.That(args.EnableClientSessionCreation, Is.Null);
    }

    [Test]
    public void RaidClientStartArgs_CarryTheFingerprintedAppVersionAndNeverCreateASession()
    {
        FusionAppSettings settings = CreateFingerprintedSettings(out string expected);

        StartGameArgs args = FusionSessionLauncher.BuildSessionStartGameArgs(
            GameMode.Client, "RAID-123456", new byte[] { 7 }, _sceneManager, _objectProvider, -1, settings);

        Assert.That(args.ObjectProvider, Is.SameAs(_objectProvider));
        Assert.That(args.CustomPhotonAppSettings.AppVersion, Is.EqualTo(expected));
        Assert.That(args.GameMode, Is.EqualTo(GameMode.Client));
        Assert.That(args.EnableClientSessionCreation, Is.False);
        Assert.That(args.Scene.HasValue, Is.False);
        Assert.That(args.IsOpen, Is.Null);
        Assert.That(args.IsVisible, Is.Null);
    }

    [Test]
    public void RaidReconnectStartArgs_CarryTheFingerprintedAppVersionAndNeverCreateASession()
    {
        FusionAppSettings settings = CreateFingerprintedSettings(out string expected);
        byte[] token = { 9 };

        StartGameArgs args = FusionSessionLauncher.BuildReconnectStartGameArgs(
            "RAID-654321", token, _sceneManager, _objectProvider, settings);

        Assert.That(args.ObjectProvider, Is.SameAs(_objectProvider));
        Assert.That(args.CustomPhotonAppSettings, Is.SameAs(settings));
        Assert.That(args.CustomPhotonAppSettings.AppVersion, Is.EqualTo(expected));
        Assert.That(args.GameMode, Is.EqualTo(GameMode.Client));
        Assert.That(args.SessionName, Is.EqualTo("RAID-654321"));
        Assert.That(args.PlayerCount, Is.EqualTo(FusionSessionLauncher.RaidPlayerCapacity));
        Assert.That(args.ConnectionToken, Is.SameAs(token));
        Assert.That(args.EnableClientSessionCreation, Is.False);
    }

    [TestCase(GameMode.Host, true)]
    [TestCase(GameMode.Client, false)]
    public void HostMigrationReplacementStartArgs_CarryTheFingerprintedAppVersion(GameMode mode, bool expectsRestoreCallback)
    {
        FusionAppSettings settings = CreateFingerprintedSettings(out string expected);
        var scene = new NetworkSceneInfo();
        scene.AddSceneRef(SceneRef.FromIndex(3), LoadSceneMode.Single);
        Action<NetworkRunner> restore = _ => { };
        byte[] token = { 6 };

        StartGameArgs args = HostMigrationLifecycleController.BuildReplacementStartGameArgs(
            mode, null, restore, token, scene, _objectProvider, settings);

        Assert.That(args.ObjectProvider, Is.SameAs(_objectProvider));
        Assert.That(args.CustomPhotonAppSettings, Is.SameAs(settings));
        Assert.That(args.CustomPhotonAppSettings.AppVersion, Is.EqualTo(expected));
        Assert.That(args.GameMode, Is.EqualTo(mode));
        Assert.That(args.HostMigrationResume, expectsRestoreCallback ? Is.SameAs(restore) : Is.Null);
        Assert.That(args.ConnectionToken, Is.SameAs(token));
        Assert.That(args.PlayerCount, Is.EqualTo(RaidSessionRules.MaxParticipants));
        Assert.That(args.Scene, Is.EqualTo((NetworkSceneInfo?)scene));
        Assert.That(args.IsOpen, Is.True);
        Assert.That(args.IsVisible, Is.False);
    }

    [Test]
    public void StartArgsBuilders_RejectMissingAppSettings()
    {
        var scene = new NetworkSceneInfo();

        Assert.Throws<ArgumentNullException>(() =>
            HubSessionLauncher.BuildStartGameArgs(scene, _sceneManager, null, null));
        Assert.Throws<ArgumentNullException>(() =>
            FusionSessionLauncher.BuildSessionStartGameArgs(GameMode.Host, "RAID", null, _sceneManager, _objectProvider, -1, null));
        Assert.Throws<ArgumentNullException>(() =>
            FusionSessionLauncher.BuildReconnectStartGameArgs("RAID", null, _sceneManager, _objectProvider, null));
        Assert.Throws<ArgumentNullException>(() =>
            HostMigrationLifecycleController.BuildReplacementStartGameArgs(GameMode.Client, null, null, null, scene, _objectProvider, null));
    }

    [Test]
    public void EveryStartGameArgsInGameScripts_AssignsCustomPhotonAppSettings()
    {
        // Structural guard for future session-start paths: a new StartGameArgs without the shared
        // content-versioned settings would silently join the unversioned Photon world.
        var offenders = new List<string>();
        foreach (string path in Directory.GetFiles("Assets/Scripts", "*.cs", SearchOption.AllDirectories))
        {
            foreach (int line in FindStartGameArgsWithoutAppSettings(File.ReadAllText(path)))
            {
                offenders.Add($"{path}:{line}");
            }
        }

        Assert.That(offenders, Is.Empty,
            "Every `new StartGameArgs` in game scripts must be an object initializer that sets " +
            "CustomPhotonAppSettings from SessionAppSettings.");
    }

    [Test]
    public void StartGameArgsScanner_ChecksEveryOccurrenceNotJustTheFile()
    {
        const string compliant = "var a = new StartGameArgs\n{\n    GameMode = GameMode.Host,\n    CustomPhotonAppSettings = s\n};\n";
        const string missing = "var b = new StartGameArgs { GameMode = GameMode.Client };\n";

        Assert.That(FindStartGameArgsWithoutAppSettings(compliant), Is.Empty);
        Assert.That(FindStartGameArgsWithoutAppSettings("return new StartGameArgs(){CustomPhotonAppSettings=s,GameMode=m};"), Is.Empty);
        Assert.That(FindStartGameArgsWithoutAppSettings(compliant + missing), Is.EqualTo(new[] { 6 }),
            "A compliant occurrence must not excuse a second, non-compliant one in the same file.");
        Assert.That(FindStartGameArgsWithoutAppSettings(missing + compliant), Is.EqualTo(new[] { 1 }));
        Assert.That(FindStartGameArgsWithoutAppSettings("var a = new StartGameArgs();\na.CustomPhotonAppSettings = s;"), Has.Count.EqualTo(1),
            "Only object initializers count.");
        Assert.That(FindStartGameArgsWithoutAppSettings(
            "var a = new StartGameArgs\n{\n    // CustomPhotonAppSettings = s,\n    /* CustomPhotonAppSettings = s */\n    SessionName = \"CustomPhotonAppSettings = s\"\n};"),
            Has.Count.EqualTo(1), "Comments and string literals must not satisfy the check.");
        Assert.That(FindStartGameArgsWithoutAppSettings(
            "var a = new StartGameArgs\n{\n    SessionProperties = new Dictionary<string, SessionProperty> { { \"k\", 1 } },\n    CustomPhotonAppSettings = s\n};"),
            Is.Empty, "Nested initializers must not hide the assignment.");
        Assert.That(FindStartGameArgsWithoutAppSettings(
            "var a = new StartGameArgs\n{\n    SessionProperties = new Dictionary<string, SessionProperty> { { \"k\", 1 }, CustomPhotonAppSettings = s }\n};"),
            Has.Count.EqualTo(1), "Only an assignment of the StartGameArgs initializer itself counts.");
    }

    /// <summary>Returns the 1-based line of every `new StartGameArgs` that is not an initializer assigning the settings.</summary>
    private static List<int> FindStartGameArgsWithoutAppSettings(string source)
    {
        var offenders = new List<int>();
        string code = StripCommentsKeepingLines(source);
        var assignment = new System.Text.RegularExpressions.Regex(@"(?<![\w.])CustomPhotonAppSettings\s*=(?!=)");

        foreach (System.Text.RegularExpressions.Match match in
                 System.Text.RegularExpressions.Regex.Matches(code, @"\bnew\s+StartGameArgs\b"))
        {
            int line = 1;
            for (int i = 0; i < match.Index; i++)
            {
                if (code[i] == '\n') line++;
            }

            int position = SkipWhitespace(code, match.Index + match.Length);
            if (position < code.Length && code[position] == '(')
            {
                position = SkipWhitespace(code, position + 1);
                position = position < code.Length && code[position] == ')'
                    ? SkipWhitespace(code, position + 1)
                    : -1;
            }

            if (position < 0 || position >= code.Length || code[position] != '{')
            {
                offenders.Add(line);
                continue;
            }

            if (!assignment.IsMatch(TopLevelInitializerText(code, position)))
            {
                offenders.Add(line);
            }
        }

        return offenders;
    }

    private static int SkipWhitespace(string text, int position)
    {
        while (position < text.Length && char.IsWhiteSpace(text[position])) position++;
        return position;
    }

    /// <summary>Text of the brace block starting at <paramref name="open"/>, without nested blocks and string contents.</summary>
    private static string TopLevelInitializerText(string code, int open)
    {
        var text = new System.Text.StringBuilder();
        int depth = 0;
        for (int i = open; i < code.Length; i++)
        {
            char c = code[i];
            if (c == '"' || c == '\'')
            {
                i = SkipLiteral(code, i);
                continue;
            }

            if (c == '{')
            {
                depth++;
                continue;
            }

            if (c == '}')
            {
                depth--;
                if (depth == 0) break;
                continue;
            }

            if (depth == 1) text.Append(c);
        }

        return text.ToString();
    }

    /// <summary>Index of the closing quote of the string or char literal that starts at <paramref name="start"/>.</summary>
    private static int SkipLiteral(string code, int start)
    {
        char quote = code[start];
        bool verbatim = quote == '"' && start > 0 &&
                        (code[start - 1] == '@' || (code[start - 1] == '$' && start > 1 && code[start - 2] == '@'));
        int i = start + 1;
        while (i < code.Length)
        {
            if (code[i] == quote)
            {
                // A doubled quote inside a verbatim string is an escaped quote, not the end.
                if (verbatim && i + 1 < code.Length && code[i + 1] == quote)
                {
                    i += 2;
                    continue;
                }

                break;
            }

            if (code[i] == '\\' && !verbatim) i++;
            i++;
        }

        return i;
    }

    /// <summary>Removes // and block comments, keeps string literals untouched and preserves every line break.</summary>
    private static string StripCommentsKeepingLines(string source)
    {
        var result = new System.Text.StringBuilder(source.Length);
        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            if (c == '"' || c == '\'')
            {
                int end = Math.Min(SkipLiteral(source, i), source.Length - 1);
                result.Append(source, i, end - i + 1);
                i = end;
            }
            else if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                while (i < source.Length && source[i] != '\n') i++;
                if (i < source.Length) result.Append('\n');
            }
            else if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < source.Length && !(source[i] == '*' && source[i + 1] == '/'))
                {
                    if (source[i] == '\n') result.Append('\n');
                    i++;
                }

                i++;
            }
            else
            {
                result.Append(c);
            }
        }

        return result.ToString();
    }
}
#endif
