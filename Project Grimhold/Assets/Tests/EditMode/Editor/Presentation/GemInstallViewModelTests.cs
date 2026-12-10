#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;
using UnityEditor;

namespace Tests.EditMode.Presentation
{
    public sealed class GemInstallViewModelTests
    {
        [Test]
        public void ConfirmationPrefab_StaticLabelsUseTheEngarzarVerb()
        {
            var modal = AssetDatabase.LoadAssetAtPath<UnityEngine.GameObject>("Assets/Prefabs/UI/GemInstallConfirmation.prefab");
            Assert.That(modal, Is.Not.Null);

            var texts = new System.Collections.Generic.List<string>();
            foreach (var label in modal.GetComponentsInChildren<TMPro.TMP_Text>(true))
                texts.Add(label.text);

            Assert.That(texts, Has.None.Contains("Incrustar"));
            Assert.That(texts, Has.Member(GemInstallViewModel.Title));
            Assert.That(texts, Has.Member(GemInstallViewModel.ConfirmLabel));
        }

        private static GemInstallPreview Sample(int before = 1, int after = 2, int total = 2) =>
            GemInstallPreview.Create("Rubí", GemEffectCategory.Offensive, "Espada corta", before, after, total);

        [TestCase(GemEffectCategory.Offensive, "Ofensiva")]
        [TestCase(GemEffectCategory.Defensive, "Defensiva")]
        [TestCase(GemEffectCategory.Utility, "Utilidad")]
        public void Preview_NamesTheGemCategoryInSpanish(GemEffectCategory category, string label)
        {
            var preview = GemInstallPreview.Create("Rubí", category, "Espada corta", 0, 1, 2);

            Assert.That(preview.CategoryLabel, Is.EqualTo(label));
        }

        [Test]
        public void Preview_CarriesGemAndPieceBlocksAndTheSocketChange()
        {
            var preview = Sample();

            Assert.That(preview.GemName, Is.EqualTo("Rubí"));
            Assert.That(preview.PieceName, Is.EqualTo("Espada corta"));
            Assert.That(preview.SocketsUsedBefore, Is.EqualTo(1));
            Assert.That(preview.SocketsUsedAfter, Is.EqualTo(2));
            Assert.That(preview.SocketsTotal, Is.EqualTo(2));
            Assert.That(preview.SocketsChanged, Is.True);
            Assert.That(preview.SocketsPlainText, Is.EqualTo("Ranuras: 1/2 → 2/2"));
        }

        [Test]
        public void Preview_HighlightsOnlyTheChangedValue()
        {
            string rich = Sample().SocketsRichText;
            string accent = UpgradeUiPalette.RichHex(UpgradeUiPalette.Accent);

            Assert.That(rich, Is.EqualTo($"Ranuras: 1/2 → <color=#{accent}>2/2</color>"));
        }

        [Test]
        public void Preview_WithoutChange_ShowsTheUnchangedSocketsOnly()
        {
            var preview = Sample().WithoutChange();

            Assert.That(preview.SocketsChanged, Is.False);
            Assert.That(preview.SocketsUsedAfter, Is.EqualTo(1));
            Assert.That(preview.SocketsPlainText, Is.EqualTo("Ranuras: 1/2"));
            Assert.That(preview.SocketsRichText, Is.EqualTo("Ranuras: 1/2"));
            Assert.That(preview.GemName, Is.EqualTo("Rubí"));
        }

        [Test]
        public void Preview_WithoutAKnownCategory_LeavesTheCategoryEmpty()
        {
            var preview = GemInstallPreview.Create("Rubí", null, "Espada corta", 0, 1, 1);

            Assert.That(preview.CategoryLabel, Is.Empty);
        }

        [Test]
        public void Hidden_ShowsNothing()
        {
            var model = GemInstallViewModel.Hidden;

            Assert.That(model.Stage, Is.EqualTo(GemInstallStage.Hidden));
            Assert.That(model.IsVisible, Is.False);
            Assert.That(model.HasPreview, Is.False);
            Assert.That(model.ShowConfirm || model.ShowCancel || model.ShowClose || model.ShowWarning, Is.False);
        }

        [Test]
        public void ForPreview_AsksForConfirmationWithAPermanentWarning()
        {
            var model = GemInstallViewModel.ForPreview(Sample());

            Assert.That(model.Stage, Is.EqualTo(GemInstallStage.Preview));
            Assert.That(model.IsVisible && model.HasPreview, Is.True);
            Assert.That(model.ShowConfirm && model.ShowCancel, Is.True);
            Assert.That(model.ShowClose, Is.False);
            Assert.That(model.ConfirmInteractable && model.CancelInteractable, Is.True);
            Assert.That(model.ConfirmText, Is.EqualTo("Engarzar"));
            Assert.That(model.ShowWarning, Is.True);
            Assert.That(model.WarningText, Is.EqualTo("Es permanente."));
            Assert.That(model.FeedbackKind, Is.EqualTo(UpgradeFeedbackKind.None));
            Assert.That(model.FeedbackMessage, Is.Empty);
        }

        [Test]
        public void ForPending_KeepsTheModalWithBothButtonsDisabledAndTheConfirmLabelAsProgress()
        {
            var model = GemInstallViewModel.ForPending(Sample(), "Engarzando gema…");

            Assert.That(model.Stage, Is.EqualTo(GemInstallStage.Pending));
            Assert.That(model.IsVisible, Is.True);
            Assert.That(model.ShowConfirm && model.ShowCancel, Is.True);
            Assert.That(model.ConfirmText, Is.EqualTo("Engarzando gema…"));
            Assert.That(model.ConfirmInteractable, Is.False);
            Assert.That(model.CancelInteractable, Is.False);
            Assert.That(model.ShowClose, Is.False);
        }

        [Test]
        public void ForPending_WithoutALabel_FallsBackToTheConfirmLabel()
        {
            Assert.That(GemInstallViewModel.ForPending(Sample(), null).ConfirmText, Is.EqualTo("Engarzar"));
        }

        [Test]
        public void ForResult_Success_StaysOpenWithAPositivePlateAndASingleCloseButton()
        {
            var model = GemInstallViewModel.ForResult(Sample(), UpgradeFeedbackKind.Success, "Gema engarzada.");

            Assert.That(model.Stage, Is.EqualTo(GemInstallStage.Result));
            Assert.That(model.IsVisible && model.HasPreview, Is.True);
            Assert.That(model.FeedbackKind, Is.EqualTo(UpgradeFeedbackKind.Success));
            Assert.That(model.FeedbackMessage, Is.EqualTo("Gema engarzada."));
            Assert.That(model.ShowClose, Is.True);
            Assert.That(model.CloseText, Is.EqualTo("Cerrar"));
            Assert.That(model.ShowConfirm || model.ShowCancel || model.ShowWarning, Is.False);
            Assert.That(model.Preview.SocketsChanged, Is.True, "a success shows what changed");
        }

        [Test]
        public void ForResult_Error_ShowsTheFailureAndTheUnchangedSockets()
        {
            var model = GemInstallViewModel.ForResult(Sample(), UpgradeFeedbackKind.Error, "Esta pieza no tiene ranuras libres");

            Assert.That(model.FeedbackKind, Is.EqualTo(UpgradeFeedbackKind.Error));
            Assert.That(model.FeedbackMessage, Is.EqualTo("Esta pieza no tiene ranuras libres"));
            Assert.That(model.ShowClose, Is.True);
            Assert.That(model.Preview.SocketsChanged, Is.False, "nothing was installed");
            Assert.That(model.Preview.SocketsPlainText, Is.EqualTo("Ranuras: 1/2"));
        }

        [Test]
        public void ForResult_WithoutAPreview_StillShowsTheOutcome()
        {
            var model = GemInstallViewModel.ForResult(null, UpgradeFeedbackKind.Error, "No se pudo engarzar la gema");

            Assert.That(model.IsVisible, Is.True);
            Assert.That(model.HasPreview, Is.False);
            Assert.That(model.FeedbackMessage, Is.EqualTo("No se pudo engarzar la gema"));
        }

        [Test]
        public void Counter_ReadsTheSocketsOfAnInstanceAndOfARaidRecord()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>("Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
            Assert.That(catalog.TryGet("rapier", out var weapon), Is.True);
            Assert.That(catalog.TryGet("GEM_AGILITY_FRAGMENT", out var gem), Is.True);
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, weapon.WeaponDefinition.NaturalScalingAttribute,
                2, default, default, out var empty, out _), Is.True);
            Assert.That(empty.TryInstallGem(gem, out var filled, out _), Is.True);

            Assert.That(GemInstallSocketCounter.CountOccupied(null), Is.Zero);
            Assert.That(GemInstallSocketCounter.CountOccupied(new EquipmentInstance("123456789012345678901234", empty)), Is.Zero);
            Assert.That(GemInstallSocketCounter.CountOccupied(new EquipmentInstance("123456789012345678901234", filled)), Is.EqualTo(1));

            Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(filled, weapon.WeaponDefinition.NaturalScalingAttribute, catalog,
                out var record, out _), Is.True);
            Assert.That(GemInstallSocketCounter.TryCount(record, weapon, catalog, out int used, out int total), Is.True);
            Assert.That((used, total), Is.EqualTo((1, 2)));
        }

        [Test]
        public void Counter_RejectsAPieceThatCannotCarrySockets()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>("Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
            Assert.That(catalog.TryGet("GEM_AGILITY_FRAGMENT", out var gem), Is.True);

            Assert.That(GemInstallSocketCounter.TryCount(default, gem, catalog, out _, out _), Is.False);
        }
    }
}
#endif
