/////////////////////////////////////////////////////////////////////////////////////////////////////
//
// Audiokinetic Wwise generated include file. Do not edit.
//
/////////////////////////////////////////////////////////////////////////////////////////////////////

#ifndef __WWISE_IDS_H__
#define __WWISE_IDS_H__

#include <AK/SoundEngine/Common/AkTypes.h>

namespace AK
{
    namespace EVENTS
    {
        static const AkUniqueID AMBEM_FIRE_PLAY = 1233590869U;
        static const AkUniqueID AMBEM_FIRE_STOP = 3695554355U;
        static const AkUniqueID ATTACK_HIT_MAIN = 2610636565U;
        static const AkUniqueID ATTACK_HIT_OFF = 3931965393U;
        static const AkUniqueID ATTACK_HIT_PROJECTILE = 4168432423U;
        static const AkUniqueID ATTACK_SWING_MAIN = 2684651110U;
        static const AkUniqueID ATTACK_SWING_OFF = 1546826112U;
        static const AkUniqueID BOW_CHARGE = 2260571858U;
        static const AkUniqueID BOW_NEWARROW = 1816003667U;
        static const AkUniqueID BOW_RELEASE = 3821338389U;
        static const AkUniqueID DESTRUCTIBLE_BREAK = 2267473127U;
        static const AkUniqueID DESTRUCTIBLE_DAMAGE = 3632218329U;
        static const AkUniqueID DESTRUCTIBLE_WARNING = 1702559286U;
        static const AkUniqueID ENEMY_ATTACK = 1781417190U;
        static const AkUniqueID ENEMY_DAMAGE_IMMUNE = 2322772043U;
        static const AkUniqueID ENEMY_DAMAGE_TAKEN = 1678451289U;
        static const AkUniqueID ENEMY_DEATH = 1205999388U;
        static const AkUniqueID ENEMY_STEP = 3434276988U;
        static const AkUniqueID EQUIP_WEAPON_MAIN = 563264786U;
        static const AkUniqueID EQUIP_WEAPON_OFF = 1790517804U;
        static const AkUniqueID GHOST_ATACK_START = 4207786396U;
        static const AkUniqueID GHOST_ATTACK_EXE = 2455972616U;
        static const AkUniqueID GHOST_ATTACK_FAIL = 3670756788U;
        static const AkUniqueID GHOST_DEATH = 51221297U;
        static const AkUniqueID GHOST_OFF = 3538539236U;
        static const AkUniqueID GHOST_ON = 11861182U;
        static const AkUniqueID OPEN_COFFIN = 2710052903U;
        static const AkUniqueID PLAYER_STEP = 3461836331U;
        static const AkUniqueID PLAYERHEALTH_DAMAGETAKEN = 3329409625U;
        static const AkUniqueID PLAYERHEALTH_DEATH = 1885175403U;
        static const AkUniqueID PLAYERHEALTH_DOWNED = 3298169184U;
        static const AkUniqueID SHIELDATTACKBLOCKED = 603880810U;
        static const AkUniqueID SKELETON_ATTACKCHARGE = 1107606179U;
        static const AkUniqueID SKELETON_ATTACKTHROW = 3606714829U;
        static const AkUniqueID START = 1281810935U;
        static const AkUniqueID WEAPON_CHARGE_MAIN = 827222036U;
        static const AkUniqueID WEAPON_CHARGE_OFF = 2811640634U;
        static const AkUniqueID WEAPON_RELEASE_MAIN = 2579850677U;
        static const AkUniqueID WEAPON_RELEASE_OFF = 3909242097U;
    } // namespace EVENTS

    namespace STATES
    {
        namespace SI
        {
            static const AkUniqueID GROUP = 1584861549U;

            namespace STATE
            {
                static const AkUniqueID NEW_STATE = 2021425847U;
                static const AkUniqueID NONE = 748895195U;
            } // namespace STATE
        } // namespace SI

    } // namespace STATES

    namespace SWITCHES
    {
        namespace DESTRUCTIBLETYPE
        {
            static const AkUniqueID GROUP = 526754303U;

            namespace SWITCH
            {
                static const AkUniqueID BREAKABLE_FLOOR = 2736592221U;
                static const AkUniqueID CERAMIC_JAR = 322749345U;
                static const AkUniqueID WOOD_CRATE = 1778046662U;
            } // namespace SWITCH
        } // namespace DESTRUCTIBLETYPE

        namespace ENEMYTYPE
        {
            static const AkUniqueID GROUP = 3807720919U;

            namespace SWITCH
            {
                static const AkUniqueID SKELETON = 3478279848U;
                static const AkUniqueID SLIME = 3803999823U;
                static const AkUniqueID SPECTER = 3069358513U;
            } // namespace SWITCH
        } // namespace ENEMYTYPE

        namespace MATERIAL
        {
            static const AkUniqueID GROUP = 3865314626U;

            namespace SWITCH
            {
                static const AkUniqueID CERAMIC = 1968058251U;
                static const AkUniqueID CHAINMAIL = 1842129769U;
                static const AkUniqueID CLOTH = 1367384683U;
                static const AkUniqueID GHOST = 4023194814U;
                static const AkUniqueID GRASS = 4248645337U;
                static const AkUniqueID GRAVEL = 2185786256U;
                static const AkUniqueID LEATHER = 3624926856U;
                static const AkUniqueID LEATHERCLOTH = 1771326556U;
                static const AkUniqueID METAL = 2473969246U;
                static const AkUniqueID PLATE = 282449107U;
                static const AkUniqueID SHIELD = 1161967626U;
                static const AkUniqueID STONE = 1216965916U;
                static const AkUniqueID WALL = 2108779961U;
                static const AkUniqueID WOOD = 2058049674U;
            } // namespace SWITCH
        } // namespace MATERIAL

        namespace PLAYERBOOTSMATERIAL
        {
            static const AkUniqueID GROUP = 306622790U;

            namespace SWITCH
            {
                static const AkUniqueID CLOTH = 1367384683U;
                static const AkUniqueID LEATHER = 3624926856U;
                static const AkUniqueID PLATE = 282449107U;
            } // namespace SWITCH
        } // namespace PLAYERBOOTSMATERIAL

        namespace PROJECTILETYPE
        {
            static const AkUniqueID GROUP = 2011258708U;

            namespace SWITCH
            {
                static const AkUniqueID ARROW = 1197258740U;
                static const AkUniqueID BONE = 1744723399U;
                static const AkUniqueID MAGIC = 1880439950U;
            } // namespace SWITCH
        } // namespace PROJECTILETYPE

        namespace WEAPONMAIN
        {
            static const AkUniqueID GROUP = 959059962U;

            namespace SWITCH
            {
                static const AkUniqueID ARMING_SWORD = 3722124453U;
                static const AkUniqueID COMPOUND_BOW = 3101202163U;
                static const AkUniqueID GREAT_HAMMER = 562265825U;
                static const AkUniqueID LIGHT_CROSSBOW = 2684493498U;
                static const AkUniqueID LONG_BOW = 4157443946U;
                static const AkUniqueID LONG_SWORD = 3859681061U;
                static const AkUniqueID MAGIC_CINQUEDEA = 4293163990U;
                static const AkUniqueID MAGIC_STAFF = 760977705U;
                static const AkUniqueID MAGIC_SWORD = 1566996692U;
                static const AkUniqueID MAGIC_WAND = 4012377915U;
                static const AkUniqueID RAPIER = 1238745546U;
                static const AkUniqueID RONDEL_DAGGER = 2446852934U;
                static const AkUniqueID SHIELD = 1161967626U;
                static const AkUniqueID SPELL_BOOK = 3177542203U;
                static const AkUniqueID TRAINING_DAGGER = 3831771100U;
                static const AkUniqueID TRAINING_SHORT_SWORD = 782334590U;
                static const AkUniqueID TRAINING_WAND = 760439952U;
                static const AkUniqueID ZWEIHANDER = 1692362604U;
            } // namespace SWITCH
        } // namespace WEAPONMAIN

        namespace WEAPONOFF
        {
            static const AkUniqueID GROUP = 3320516260U;

            namespace SWITCH
            {
                static const AkUniqueID ARMING_SWORD = 3722124453U;
                static const AkUniqueID MAGIC_CINQUEDEA = 4293163990U;
                static const AkUniqueID MAGIC_SWORD = 1566996692U;
                static const AkUniqueID MAGIC_WAND = 4012377915U;
                static const AkUniqueID RAPIER = 1238745546U;
                static const AkUniqueID RONDEL_DAGGER = 2446852934U;
                static const AkUniqueID SHIELD = 1161967626U;
                static const AkUniqueID TRAINING_DAGGER = 3831771100U;
                static const AkUniqueID TRAINING_SHORT_SWORD = 782334590U;
                static const AkUniqueID TRAINING_WAND = 760439952U;
            } // namespace SWITCH
        } // namespace WEAPONOFF

        namespace XXXWEAPONMAIN
        {
            static const AkUniqueID GROUP = 2494897972U;

            namespace SWITCH
            {
                static const AkUniqueID ARCO = 3652584302U;
                static const AkUniqueID BALLESTA = 1843482499U;
                static const AkUniqueID CORTELIGERO = 243844910U;
                static const AkUniqueID CORTEMEDIO = 2759381980U;
                static const AkUniqueID ESPADASHIBRIDAS = 1199884518U;
                static const AkUniqueID IMPACTOCONTUNDENTE = 3889876249U;
                static const AkUniqueID LIBRO = 2068852883U;
                static const AkUniqueID VARITACETROBASTON = 1629260340U;
            } // namespace SWITCH
        } // namespace XXXWEAPONMAIN

    } // namespace SWITCHES

    namespace GAME_PARAMETERS
    {
        static const AkUniqueID SS_AIR_FEAR = 1351367891U;
        static const AkUniqueID SS_AIR_FREEFALL = 3002758120U;
        static const AkUniqueID SS_AIR_FURY = 1029930033U;
        static const AkUniqueID SS_AIR_MONTH = 2648548617U;
        static const AkUniqueID SS_AIR_PRESENCE = 3847924954U;
        static const AkUniqueID SS_AIR_RPM = 822163944U;
        static const AkUniqueID SS_AIR_SIZE = 3074696722U;
        static const AkUniqueID SS_AIR_STORM = 3715662592U;
        static const AkUniqueID SS_AIR_TIMEOFDAY = 3203397129U;
        static const AkUniqueID SS_AIR_TURBULENCE = 4160247818U;
        static const AkUniqueID VISIBILITY = 3465993529U;
        static const AkUniqueID VOLUME_MASTER = 3695994288U;
        static const AkUniqueID VOLUME_MUSIC = 3891337659U;
        static const AkUniqueID VOLUME_SFX = 3673881719U;
    } // namespace GAME_PARAMETERS

    namespace BANKS
    {
        static const AkUniqueID INIT = 1355168291U;
        static const AkUniqueID GENERAL = 133642231U;
    } // namespace BANKS

    namespace BUSSES
    {
        static const AkUniqueID AMBIENCE = 85412153U;
        static const AkUniqueID MAIN_AUDIO_BUS = 2246998526U;
        static const AkUniqueID MUSIC = 3991942870U;
        static const AkUniqueID NPCS = 833916109U;
        static const AkUniqueID PLAYER = 1069431850U;
        static const AkUniqueID SFX = 393239870U;
        static const AkUniqueID UI = 1551306167U;
    } // namespace BUSSES

    namespace AUDIO_DEVICES
    {
        static const AkUniqueID NO_OUTPUT = 2317455096U;
        static const AkUniqueID SYSTEM = 3859886410U;
    } // namespace AUDIO_DEVICES

}// namespace AK

#endif // __WWISE_IDS_H__
