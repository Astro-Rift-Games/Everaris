using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.SceneManagement;

/// <summary>
/// Gestor central de audio. Persiste entre escenas y maneja un pool de AudioSources para SFX,
/// además de un AudioSource dedicado para música.
/// </summary>
public sealed class AudioManager : MonoBehaviour, IAudioVolumeControl
{
    public static AudioManager Instance { get; private set; }

    private AudioVolumeSettingsStore _volumeSettings;
    private bool _hasStarted;
    private IWwiseVolumeRtpcSink _wwiseVolumeSinkOverride;
    private bool _wwiseVolumesSynced;

    private IWwiseVolumeRtpcSink ActiveWwiseVolumeSink => _wwiseVolumeSinkOverride ?? WwiseGlobalVolumeRtpcSink.Instance;

    internal void SetWwiseVolumeSinkOverride(IWwiseVolumeRtpcSink sink)
    {
        _wwiseVolumeSinkOverride = sink;
        _wwiseVolumesSynced = false;
    }

    public float MasterVolume => VolumeSettings.MasterVolume;
    public float MusicVolume => VolumeSettings.MusicVolume;
    public float SfxVolume => VolumeSettings.SfxVolume;

    private AudioVolumeSettingsStore VolumeSettings =>
        _volumeSettings ?? (_volumeSettings = new AudioVolumeSettingsStore());

    [Header("Mixer Configuration")]
    [SerializeField] private AudioMixer _mixer;
    [SerializeField] private AudioMixerGroup _sfxGroup;
    [SerializeField] private AudioMixerGroup _musicGroup;

    [Header("Pool Configuration")]
    [SerializeField, Min(1)] private int _sfxPoolSize = 16;

    [Header("Spatial Configuration")]
    [Tooltip("Rolloff and distance range of every 3D SFX source (pooled, created or owner-controlled).")]
    [SerializeField] private AudioSpatialSettings _spatialSettings = new AudioSpatialSettings();

    [Header("Elevation Attenuation (Doc 24 §5.1 / TASK-360)")]
    [SerializeField] private ElevationConfig _elevationConfig;

    private byte _listenerFloorIndex;
    private ElevationBand _listenerElevationBand = ElevationBand.Base;

    public byte ListenerFloorIndex => _listenerFloorIndex;
    public ElevationBand ListenerElevationBand => _listenerElevationBand;

    public void SetListenerElevationContext(byte floorIndex, ElevationBand band)
    {
        _listenerFloorIndex = floorIndex;
        _listenerElevationBand = ElevationMath.ClampBand((int)band);
    }

    /// <summary>
    /// Resets the listener elevation context back to Floor 0 / Base (Z0) so Raid elevation
    /// attenuation never leaks into Lobby-Town or MainMenu (TASK-360).
    /// </summary>
    public void ResetListenerElevationContext()
    {
        _listenerFloorIndex = 0;
        _listenerElevationBand = ElevationBand.Base;
    }

    public void SetElevationConfig(ElevationConfig config)
    {
        _elevationConfig = config;
    }

    /// <summary>
    /// Computes the elevation attenuation multiplier for a world SFX from (<paramref name="sourceFloor"/>, <paramref name="sourceBand"/>).
    /// </summary>
    public float ComputeElevationVolumeMultiplier(
        Vector3 worldPosition,
        byte sourceFloor,
        ElevationBand sourceBand,
        bool hasOpenVerticalConnection = false,
        int additionalSolidWalls = 0)
    {
        bool openConnection = hasOpenVerticalConnection ||
            HasOpenVerticalConnectionBetween(_listenerFloorIndex, _listenerElevationBand, sourceFloor, sourceBand, worldPosition);
        return ElevationAudioAttenuationRules.ResolveVolumeMultiplier(
            ElevationAudioAttenuationRules.ClassifyAcousticPath(
                _listenerFloorIndex,
                _listenerElevationBand,
                sourceFloor,
                sourceBand,
                openConnection,
                additionalSolidWalls),
            _elevationConfig);
    }

    private static bool HasOpenVerticalConnectionBetween(
        byte listenerFloor,
        ElevationBand listenerBand,
        byte sourceFloor,
        ElevationBand sourceBand,
        Vector2 sourcePosition)
    {
        if (listenerFloor != sourceFloor || listenerBand == sourceBand)
        {
            return false;
        }

        var floors = NetworkBreakableFloor.Active;
        for (int i = 0; i < floors.Count; i++)
        {
            NetworkBreakableFloor bf = floors[i];
            if (bf == null || !bf.IsOpenAperture || bf.FloorIndex != sourceFloor) continue;
            bool spansBands = (bf.UpperBand == listenerBand && bf.LowerBand == sourceBand) ||
                              (bf.UpperBand == sourceBand && bf.LowerBand == listenerBand);
            if (spansBands && ((Vector2)bf.transform.position - sourcePosition).sqrMagnitude <= 64f)
            {
                return true;
            }
        }

        var stairs = StructuralStairZone.Active;
        for (int i = 0; i < stairs.Count; i++)
        {
            StructuralStairZone stair = stairs[i];
            if (stair == null || stair.FloorIndex != sourceFloor) continue;
            bool spansBands = (stair.UpperBand == listenerBand && stair.LowerBand == sourceBand) ||
                              (stair.UpperBand == sourceBand && stair.LowerBand == listenerBand);
            if (spansBands && (stair.LowerAnchorWorld - sourcePosition).sqrMagnitude <= 64f)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Plays a world 3D SFX attenuated by elevation delta and solid barriers (Doc 24 §5.1, TASK-360).
    /// Same-cota unobstructed sounds play at 100% of their configured volume.
    /// </summary>
    public void PlaySfxAtElevation(
        in CustomClip config,
        Vector3 worldPosition,
        byte sourceFloor,
        ElevationBand sourceBand,
        bool hasOpenVerticalConnection = false,
        int additionalSolidWalls = 0,
        SfxSpatialMode spatial = SfxSpatialMode.World3D)
    {
        if (!config.IsValid) return;

        float multiplier = ComputeElevationVolumeMultiplier(
            worldPosition, sourceFloor, sourceBand, hasOpenVerticalConnection, additionalSolidWalls);

        AudioSource source = GetNextSfxSource();
        source.transform.position = worldPosition;
        ApplyConfigToSource(config, source);
        source.volume = Mathf.Clamp01(source.volume * multiplier);
        ApplySpatialMode(source, spatial);
        source.Play();
    }

    /// <summary>
    /// AudioClip overload for world 3D SFX attenuated by elevation delta (Doc 24 §5.1, TASK-360).
    /// </summary>
    public void PlaySfxAtElevation(
        AudioClip clip,
        Vector3 worldPosition,
        byte sourceFloor,
        ElevationBand sourceBand,
        float volume = 1f,
        float pitch = 1f,
        bool hasOpenVerticalConnection = false,
        int additionalSolidWalls = 0,
        SfxSpatialMode spatial = SfxSpatialMode.World3D)
    {
        if (clip == null) return;

        float multiplier = ComputeElevationVolumeMultiplier(
            worldPosition, sourceFloor, sourceBand, hasOpenVerticalConnection, additionalSolidWalls);

        AudioSource source = GetNextSfxSource();
        source.transform.position = worldPosition;
        source.clip = clip;
        source.volume = Mathf.Clamp01(volume * multiplier);
        source.pitch = pitch;
        source.spatialBlend = spatial == SfxSpatialMode.World3D ? 1f : 0f;
        source.loop = false;
        source.Play();
    }
    
    private AudioSource[] _sfxSources;
    private bool[] _sfxPlaying;       // Scratch buffer: avoids allocating on every selection.
    private long[] _sfxStartOrder;    // Monotonic start stamp per pooled source.
    private long _sfxStartCounter;

    private AudioSource _musicSource;

    private void Awake()
    {
        // Singleton pattern con persistencia
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        transform.SetParent(null); // Debe estar en el root para DontDestroyOnLoad
        DontDestroyOnLoad(gameObject);
        ResetListenerElevationContext();
        SceneManager.sceneLoaded += OnSceneLoaded;

        InitializeSfxPool();
        InitializeMusicSource();
    }

    private void Start()
    {
        if (Instance != this) return;

        _hasStarted = true;
        SetVolumeParam("MasterVolume", MasterVolume);
        SetVolumeParam("MusicVolume", MusicVolume);
        SetVolumeParam("SFXVolume", SfxVolume);
        SyncWwiseVolumes();
    }

    private void Update()
    {
        if (Instance == this && _hasStarted && !_wwiseVolumesSynced)
        {
            SyncWwiseVolumes();
        }
    }

    private void OnDestroy()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        // Domain reload may be disabled, so a destroyed manager must not stay published.
        if (Instance == this) Instance = null;
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (mode == LoadSceneMode.Single)
        {
            ResetListenerElevationContext();
        }
    }

    private void InitializeSfxPool()
    {
        _sfxSources = new AudioSource[_sfxPoolSize];
        _sfxPlaying = new bool[_sfxPoolSize];
        _sfxStartOrder = new long[_sfxPoolSize];
        GameObject sfxParent = new GameObject("SFX_Pool");
        sfxParent.transform.SetParent(transform);

        for (int i = 0; i < _sfxPoolSize; i++)
        {
            _sfxSources[i] = CreateSfxSource(sfxParent.transform, $"SFX_Source_{i}");
        }
    }

    /// <summary>Central rolloff/min/max distance applied to every SFX source.</summary>
    public AudioSpatialSettings SpatialSettings => _spatialSettings ?? (_spatialSettings = new AudioSpatialSettings());

    /// <summary>Applies the central spatial settings to an owner-controlled SFX source.</summary>
    public void ApplySpatialSettings(AudioSource source)
    {
        SpatialSettings.Apply(source);
    }

    /// <summary>Creates an owner-controlled SFX source with the same routing as pooled one-shots.</summary>
    public AudioSource CreateSfxSource(Transform owner, string sourceName)
    {
        GameObject go = new GameObject(sourceName);
        go.transform.SetParent(owner, false);
        AudioSource source = go.AddComponent<AudioSource>();
        source.outputAudioMixerGroup = _sfxGroup;
        source.playOnAwake = false;
        ApplySpatialSettings(source);
        return source;
    }

    private void InitializeMusicSource()
    {
        GameObject go = new GameObject("Music_Source");
        go.transform.SetParent(transform);
        
        _musicSource = go.AddComponent<AudioSource>();
        _musicSource.outputAudioMixerGroup = _musicGroup;
        _musicSource.playOnAwake = false;
        _musicSource.loop = true;
    }

    /// <summary>
    /// Reproduce un SFX utilizando un AudioSource del pool.
    /// Soporta posicionamiento espacial (3D) si el config lo indica; <paramref name="spatial"/> lo fuerza a 2D o 3D.
    /// </summary>
    public void PlaySfx(in CustomClip config, Vector3 worldPosition = default, SfxSpatialMode spatial = SfxSpatialMode.Default)
    {
        if (!config.IsValid) return;

        AudioSource source = GetNextSfxSource();
        
        source.transform.position = worldPosition;
        ApplyConfigToSource(config, source);
        ApplySpatialMode(source, spatial);

        source.Play();
    }

    /// <summary>
    /// Reproduce un clip SFX individual utilizando un AudioSource del pool.
    /// Sin <paramref name="spatial"/> el clip es 2D; usar <see cref="SfxSpatialMode.World3D"/> para eventos del mundo.
    /// </summary>
    public void PlaySfx(AudioClip clip, Vector3 worldPosition = default, float volume = 1f, float pitch = 1f,
        SfxSpatialMode spatial = SfxSpatialMode.Default)
    {
        if (clip == null) return;

        AudioSource source = GetNextSfxSource();
        source.transform.position = worldPosition;
        source.clip = clip;
        source.volume = Mathf.Clamp01(volume);
        source.pitch = pitch;
        source.spatialBlend = spatial == SfxSpatialMode.World3D ? 1f : 0f;
        source.loop = false;
        source.Play();
    }

    /// <summary>
    /// Reproduce un SFX inyectando la configuración en un AudioSource externo.
    /// Útil para objetos que controlan su propio AudioSource (ej: un motor loopeando).
    /// </summary>
    public void PlaySfxAttached(in CustomClip config, AudioSource source)
    {
        if (!config.IsValid || source == null) return;

        ApplyConfigToSource(config, source);
        source.Play();
    }

    private AudioSource GetNextSfxSource()
    {
        // Una voz libre si existe; con el pool lleno, roba la que empezó a sonar antes.
        for (int i = 0; i < _sfxPoolSize; i++)
            _sfxPlaying[i] = _sfxSources[i].isPlaying;

        int index = SfxVoiceSelector.Select(_sfxPlaying, _sfxStartOrder);
        _sfxStartOrder[index] = ++_sfxStartCounter;
        return _sfxSources[index];
    }

    private static void ApplySpatialMode(AudioSource source, SfxSpatialMode spatial)
    {
        if (spatial == SfxSpatialMode.Flat2D) source.spatialBlend = 0f;
        else if (spatial == SfxSpatialMode.World3D) source.spatialBlend = 1f;
    }

    private void ApplyConfigToSource(in CustomClip config, AudioSource source)
    {
        source.clip = config.GetRandomClip();
        source.volume = config.Volume;
        source.pitch = config.Pitch;
        source.spatialBlend = config.SpatialBlend;
        source.loop = config.Loop;
    }

    /// <summary>
    /// Reproduce música de fondo en el canal de música.
    /// (El crossfade se puede implementar aquí a futuro).
    /// </summary>
    public void PlayMusic(in CustomClip config, float crossfadeDuration = 0f)
    {
        if (!config.IsValid) return;

        ApplyConfigToSource(config, _musicSource);
        
        if (!_musicSource.isPlaying)
        {
            _musicSource.Play();
        }
    }

    /// <summary>Track assigned to the music channel; null when none was requested or it was stopped.</summary>
    public AudioClip CurrentMusicClip => _musicSource != null ? _musicSource.clip : null;

    public void StopMusic(float fadeDuration = 0f)
    {
        _musicSource.Stop();
        _musicSource.clip = null;
    }

    // =========================================================================
    // Control de Volumen Global
    // Mapea valores normalizados (0-1) a decibeles (-80dB a 0dB aprox)
    // =========================================================================

    public void SetMasterVolume(float normalizedVolume)
    {
        VolumeSettings.SetMasterVolume(normalizedVolume);
        SetVolumeParam("MasterVolume", MasterVolume);
        PushWwiseVolumeRtpc(WwiseIdHash.VolumeMasterRtpcId, MasterVolume);
    }

    public void SetSfxVolume(float normalizedVolume)
    {
        VolumeSettings.SetSfxVolume(normalizedVolume);
        SetVolumeParam("SFXVolume", SfxVolume);
        PushWwiseVolumeRtpc(WwiseIdHash.VolumeSfxRtpcId, SfxVolume);
    }

    public void SetMusicVolume(float normalizedVolume)
    {
        VolumeSettings.SetMusicVolume(normalizedVolume);
        SetVolumeParam("MusicVolume", MusicVolume);
        PushWwiseVolumeRtpc(WwiseIdHash.VolumeMusicRtpcId, MusicVolume);
    }

    private void SyncWwiseVolumes()
    {
        IWwiseVolumeRtpcSink sink = ActiveWwiseVolumeSink;
        if (sink == null || !sink.IsReady)
        {
            return;
        }

        sink.SetGlobalRtpc(WwiseIdHash.VolumeMasterRtpcId, MasterVolume);
        sink.SetGlobalRtpc(WwiseIdHash.VolumeMusicRtpcId, MusicVolume);
        sink.SetGlobalRtpc(WwiseIdHash.VolumeSfxRtpcId, SfxVolume);
        _wwiseVolumesSynced = true;
    }

    private void PushWwiseVolumeRtpc(uint rtpcId, float normalizedVolume)
    {
        IWwiseVolumeRtpcSink sink = ActiveWwiseVolumeSink;
        if (sink == null || !sink.IsReady)
        {
            _wwiseVolumesSynced = false;
            return;
        }

        sink.SetGlobalRtpc(rtpcId, normalizedVolume);
    }

    private void SetVolumeParam(string paramName, float normalizedVolume)
    {
        if (!_hasStarted || _mixer == null) return;

        // Evitar log10 de 0
        float clampedVol = Mathf.Clamp(normalizedVolume, 0.0001f, 1f);
        float db = Mathf.Log10(clampedVol) * 20f;
        _mixer.SetFloat(paramName, db);
    }
}
