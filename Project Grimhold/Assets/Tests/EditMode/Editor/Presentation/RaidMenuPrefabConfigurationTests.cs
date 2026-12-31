#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Presentation
{
    public sealed class RaidMenuPrefabConfigurationTests
    {
        private const string HudPrefabPath = "Assets/Prefabs/UI/PlayerUI/LocalGameplayHud.prefab";

        /// <summary>FIX-17: the label is truncated, not wrapped, so a narrow rect hides its last letters.</summary>
        [TestCase("Volver al pueblo")]
        [TestCase("Regreso solicitado")]
        [TestCase("Confirmar abandono")]
        [TestCase("Abandonar Incursión")]
        public void AbandonButton_FitsEveryLabelItShows(string label)
        {
            GameObject hud = PrefabUtility.LoadPrefabContents(HudPrefabPath);
            try
            {
                TMP_Text text = hud.GetComponentInChildren<RaidMenuView>(true).AbandonButtonText;

                Assert.That(text.GetPreferredValues(label).x, Is.LessThanOrEqualTo(text.rectTransform.rect.width));
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(hud);
            }
        }
    }
}
#endif
