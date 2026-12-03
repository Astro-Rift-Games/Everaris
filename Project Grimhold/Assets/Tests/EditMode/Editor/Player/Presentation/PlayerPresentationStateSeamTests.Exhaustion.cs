#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Player.Presentation
{
    public sealed partial class PlayerPresentationStateSeamTests
    {
        [Test]
        public void ExhaustionRead_OnAnUnspawnedStaminaController_IsFalseAndNeverTouchesNetworkedState()
        {
            GameObject avatar = CreateAvatar();
            var stamina = avatar.GetComponent<PlayerStaminaNetworkController>();
            Assert.That(stamina, Is.Not.Null);
            Assert.That(stamina.Object == null || !stamina.Object.IsValid, Is.True, "the preview avatar is not spawned");
            using var state = new NetworkPlayerPresentationState(
                null, null, null, null, null, null, null, stamina: stamina);

            // A [Networked] read on an object without a valid Fusion state is invalid; the guard must come first.
            bool exhausted = true;
            Assert.DoesNotThrow(() => exhausted = state.IsExhausted);
            Assert.That(exhausted, Is.False);
        }

        [Test]
        public void ExhaustionRead_WithoutAStaminaController_IsFalse()
        {
            using var state = new NetworkPlayerPresentationState(null, null, null, null, null, null, null);

            Assert.That(state.IsExhausted, Is.False);
        }

        [Test]
        public void ExhaustionAdapter_ForOwner_ResolvesTheStaminaControllerOfTheNetworkPlayer()
        {
            GameObject avatar = CreateAvatar();
            Transform visual = avatar.transform.Find("VisualRoot");
            Assert.That(visual, Is.Not.Null);

            using NetworkPlayerPresentationState state = NetworkPlayerPresentationState.ForExhaustionFeedback(visual);

            Assert.That(state, Is.Not.Null);
            Assert.That(state.IsAimReadable, Is.False, "unspawned preview: nothing readable, nothing thrown");
            Assert.That(state.IsExhausted, Is.False);
            Assert.That(state.IsDowned, Is.False);
        }
    }
}
#endif
