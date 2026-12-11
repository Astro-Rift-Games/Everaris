#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;

/// <summary>
/// Loads the Wwise "General" SoundBank once for every PlayMode test, as <c>WwiseGlobal.prefab</c>
/// (<c>AkBank</c>) does in the entry scenes. Test scenes do not contain that prefab, so without this
/// fixture every posted event (for example <c>Enemy_Damage_Taken</c> and <c>Enemy_Death</c> from
/// <c>EnemyAudioPresenter</c>) is reported by the sound engine as "Event ID not found", and that
/// unhandled error log fails the test.
/// Declared in the global namespace so NUnit applies it to all PlayMode tests in this assembly.
/// </summary>
[SetUpFixture]
public sealed class WwiseGeneralSoundBankSetUpFixture
{
    private const string GeneralSoundBank = "General";

    private bool _loaded;

    [OneTimeSetUp]
    public void LoadGeneralSoundBank()
    {
        if (!AkUnitySoundEngine.IsInitialized())
        {
            return;
        }

        AkBankManager.LoadBank(GeneralSoundBank, false, false);
        _loaded = true;
    }

    [OneTimeTearDown]
    public void UnloadGeneralSoundBank()
    {
        if (!_loaded)
        {
            return;
        }

        AkBankManager.UnloadBank(GeneralSoundBank);
        _loaded = false;
    }
}
#endif
