/// <summary>
/// Presentation sink abstraction for pushing normalized global volume RTPCs to Wwise.
/// </summary>
public interface IWwiseVolumeRtpcSink
{
    bool IsReady { get; }
    void SetGlobalRtpc(uint rtpcId, float value);
}

public sealed class WwiseGlobalVolumeRtpcSink : IWwiseVolumeRtpcSink
{
    public static readonly WwiseGlobalVolumeRtpcSink Instance = new();

    private WwiseGlobalVolumeRtpcSink() { }

    public bool IsReady => AkUnitySoundEngine.IsInitialized();

    public void SetGlobalRtpc(uint rtpcId, float value)
    {
        if (rtpcId == WwiseIdHash.InvalidId || !IsReady)
        {
            return;
        }

        AkUnitySoundEngine.SetRTPCValue(rtpcId, value);
    }
}
