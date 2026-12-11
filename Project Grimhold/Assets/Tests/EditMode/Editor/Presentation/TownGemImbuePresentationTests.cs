#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// TASK-348 T5 (S1, S2, S5, S8): the Blacksmith Gemas tab with its second mode. Imbuing needs two selections, a piece and a
    /// gem, in one row list (pieces first, then elemental gems); the view model carries the live preview, the replacement
    /// warning, the Gold cost, the block reasons and the two-step confirmation. The Arcanist and gem removal render as before.
    /// </summary>
    public sealed class TownGemImbuePresentationTests
    {
        private ImbueFixture _fx;
        private TownGemPieceOperationSession _pieces;
        private TownGemOperationsPresentation _presentation;

        [SetUp]
        public void SetUp() => Build();

        [TearDown]
        public void TearDown()
        {
            _presentation?.Dispose();
            _pieces?.Dispose();
            _fx?.Dispose();
        }

        // --- Modes per merchant --------------------------------------------------------------------------------------------

        [Test]
        public void Blacksmith_OffersGemRemovalAndImbuing_OpeningOnRemovalAsBefore()
        {
            var model = _presentation.Current;

            Assert.That(model.Modes.Select(m => (m.Operation, m.Label, m.IsSelected)), Is.EqualTo(new[]
            {
                (MerchantGemOperation.Removal, "Destruir gemas", true),
                (MerchantGemOperation.Imbuing, "Imbuir", false)
            }));
            Assert.That(model.Title, Is.EqualTo("Destruir gemas"));
            Assert.That(model.PrimaryLabel, Is.EqualTo("Destruir gemas"));
        }

        [Test]
        public void Blacksmith_StillIgnoresTheArcanistModes()
        {
            _presentation.SelectMode(MerchantGemOperation.Fusion);
            _presentation.SelectMode(MerchantGemOperation.Extraction);

            Assert.That(_presentation.Current.SelectedOperation, Is.EqualTo(MerchantGemOperation.Removal));
        }

        [Test]
        public void TheBlacksmithPresentation_RequiresTheImbueSession()
        {
            var ex = Assert.Throws<ArgumentNullException>(() =>
                new TownGemOperationsPresentation(TownMerchantType.Blacksmith, null, _pieces, _fx.Catalog));

            Assert.That(ex.ParamName, Is.EqualTo("imbue"));
        }

        [Test]
        public void TheArcanistPresentation_NeedsNoImbueSession_AndNeverOffersImbuing()
        {
            using var fusion = new TownGemFusionSession(_fx.Store, _fx.Coordinator);
            using var arcanistPieces = new TownGemPieceOperationSession(_fx.Store, _fx.Coordinator, _fx.Catalog, TownMerchantType.Arcanist);
            var presentation = new TownGemOperationsPresentation(TownMerchantType.Arcanist, fusion, arcanistPieces, _fx.Catalog);

            Assert.That(presentation.Current.Modes.Select(m => m.Operation), Is.EqualTo(new[] { MerchantGemOperation.Fusion, MerchantGemOperation.Extraction }));
            presentation.SelectMode(MerchantGemOperation.Imbuing);
            Assert.That(presentation.Current.SelectedOperation, Is.EqualTo(MerchantGemOperation.Fusion));
            presentation.Dispose();
        }

        // --- Rows and selection ----------------------------------------------------------------------------------------------

        [Test]
        public void ImbuingMode_ListsTheEligiblePiecesThenTheElementalGems()
        {
            _presentation.SelectMode(MerchantGemOperation.Imbuing);
            var model = _presentation.Current;

            Assert.That(model.SelectedOperation, Is.EqualTo(MerchantGemOperation.Imbuing));
            Assert.That(model.Title, Is.EqualTo("Imbución elemental"));
            Assert.That(model.PrimaryLabel, Is.EqualTo("Imbuir"));
            Assert.That(model.Rows.Select(r => r.LootId), Is.EqualTo(new[]
            {
                "heavy_armor_breastplate", "rapier", "shield", "rapier", ImbueFixture.FireGem, ImbueFixture.IceGem, ImbueFixture.ToxicGem
            }));
            Assert.That(model.Rows.Select(r => r.Subtitle), Is.EqualTo(new[]
            {
                "Sin imbución", "Sin imbución", "Imbución: Hielo (+15% de resistencia a Hielo)", "Imbución: Fuego (el elemento se aplica a todo el daño del golpe, sin daño adicional)",
                "Gema elemental · Inventario", "Gema elemental · Inventario", "Gema elemental · Stash"
            }));
            Assert.That(model.Rows[0].IsEquipped, Is.True);
            Assert.That(model.Rows[1].IsEquipped, Is.False);
            Assert.That(model.Rows.Count(r => r.IsSelected), Is.Zero);
            Assert.That(model.Subtitle, Is.EqualTo(MerchantGemOperationText.ImbueScopeNote), "the subtitle explains the scope once");
            Assert.That(model.PreviewText, Is.EqualTo(MerchantGemOperationText.SelectImbueHint));
            Assert.That(model.CanPrimary, Is.False);
            Assert.That(model.CanCancel, Is.False);
            _fx.AssertUnchanged();
        }

        [Test]
        public void AMagicWeapon_IsListedAndPreviewedLikeAnyOtherWeapon_AndATrainingWeaponIsNot_S6()
        {
            _fx.AddMagicWand();
            Rebuild();
            _presentation.SelectMode(MerchantGemOperation.Imbuing);

            var rows = _presentation.Current.Rows;
            Assert.That(rows.Select(r => r.LootId), Does.Contain("magic_wand"));
            Assert.That(rows.Select(r => r.LootId), Has.None.EqualTo("training_dagger"));
            _presentation.SelectItem(rows.Select(r => r.LootId).ToList().IndexOf("magic_wand"));
            _presentation.SelectItem(rows.Select(r => r.LootId).ToList().IndexOf(ImbueFixture.FireGem));

            var model = _presentation.Current;
            Assert.That(model.PreviewLines, Does.Contain("Resultado: Fuego"));
            Assert.That(model.PreviewLines, Does.Contain("Efecto: el elemento se aplica a todo el daño del golpe, sin daño adicional"));
            Assert.That(model.HasBlockReason, Is.False);
            Assert.That(model.CanPrimary, Is.True);
        }

        [Test]
        public void TheImbuingTab_NeverShowsALevel_InAnyRowPreviewOrNote()
        {
            _fx.AddMagicWand();
            Rebuild();
            _presentation.SelectMode(MerchantGemOperation.Imbuing);
            var texts = new System.Collections.Generic.List<string>();
            void Collect()
            {
                var model = _presentation.Current;
                texts.Add(model.Title);
                texts.Add(model.Subtitle);
                texts.Add(model.PreviewText);
                texts.Add(model.BlockReason);
                texts.AddRange(model.PreviewLines);
                texts.AddRange(model.Rows.Select(r => r.Subtitle));
                texts.AddRange(model.Rows.Select(r => r.TooltipBody));
            }

            Collect();
            int count = _presentation.Current.Rows.Count;
            for (int piece = 0; piece < count; piece++)
            {
                _presentation.SelectItem(piece);
                for (int gem = 0; gem < count; gem++)
                {
                    _presentation.SelectItem(gem);
                    Collect();
                }
            }

            Assert.That(texts, Is.Not.Empty);
            foreach (string text in texts) ImbueCopyAssert.HasNoLevelWording(text);
            _fx.AssertUnchanged();
        }

        [Test]
        public void GemRows_ExplainWhatTheGemWouldImbue()
        {
            _presentation.SelectMode(MerchantGemOperation.Imbuing);
            var rows = _presentation.Current.Rows;

            Assert.That(rows[4].TooltipBody, Is.EqualTo("Gema elemental · Inventario\nAl imbuir: Fuego"));
            Assert.That(rows[5].TooltipBody, Is.EqualTo("Gema elemental · Inventario\nAl imbuir: Hielo"));
            Assert.That(rows[6].TooltipBody, Is.EqualTo("Gema elemental · Stash\nAl imbuir: Tóxico"));
            Assert.That(rows[0].TooltipBody, Is.EqualTo("Sin imbución\nEquipado"));
        }

        [Test]
        public void SelectingARowPicksAPieceOrAGem_AndEachSelectionIsKeptSeparately()
        {
            _presentation.SelectMode(MerchantGemOperation.Imbuing);

            _presentation.SelectItem(1);
            Assert.That(_presentation.Current.Rows.Where(r => r.IsSelected).Select(r => r.LootId), Is.EqualTo(new[] { "rapier" }));
            Assert.That(_presentation.Current.PreviewText, Is.EqualTo(MerchantGemOperationText.SelectImbueGemHint));
            Assert.That(_presentation.Current.CanCancel, Is.True);

            _presentation.SelectItem(4);
            Assert.That(_presentation.Current.Rows.Where(r => r.IsSelected).Select(r => r.LootId), Is.EqualTo(new[] { "rapier", ImbueFixture.FireGem }));

            _presentation.SelectItem(5);
            Assert.That(_presentation.Current.Rows.Where(r => r.IsSelected).Select(r => r.LootId), Is.EqualTo(new[] { "rapier", ImbueFixture.IceGem }),
                "a gem replaces the gem and leaves the piece alone");
            _presentation.SelectItem(2);
            Assert.That(_presentation.Current.Rows.Where(r => r.IsSelected).Select(r => r.LootId), Is.EqualTo(new[] { "shield", ImbueFixture.IceGem }));

            _presentation.SelectItem(-1);
            _presentation.SelectItem(99);
            Assert.That(_presentation.Current.Rows.Count(r => r.IsSelected), Is.EqualTo(2));
            _fx.AssertUnchanged();
        }

        [Test]
        public void AGemOnly_AsksForThePiece()
        {
            _presentation.SelectMode(MerchantGemOperation.Imbuing);

            _presentation.SelectItem(4);

            Assert.That(_presentation.Current.PreviewText, Is.EqualTo(MerchantGemOperationText.SelectImbuePieceHint));
            Assert.That(_presentation.Current.CanPrimary, Is.False);
        }

        [Test]
        public void WithoutPiecesOrGems_TheTabSaysWhatIsMissing()
        {
            _fx.Mutate(s => { s.Loadout.RemoveAll(i => i.GemInstance.IsPresent); s.Stash.RemoveAll(i => i.GemInstance.IsPresent); });
            Rebuild();
            _presentation.SelectMode(MerchantGemOperation.Imbuing);
            Assert.That(_presentation.Current.PreviewText, Is.EqualTo(MerchantGemOperationText.NoElementalGemsHint));
            Assert.That(_presentation.Current.Rows, Is.Not.Empty, "the pieces are still listed");

            _fx.Mutate(s => { s.Loadout.RemoveAll(i => i.Instance != null); s.Stash.RemoveAll(i => i.Instance != null); s.PreparedEquipment = default; });
            Rebuild();
            _presentation.SelectMode(MerchantGemOperation.Imbuing);
            Assert.That(_presentation.Current.Rows, Is.Empty);
            Assert.That(_presentation.Current.PreviewText, Is.EqualTo(MerchantGemOperationText.NoImbuePiecesHint));
            Assert.That(_presentation.Current.Subtitle, Is.EqualTo(MerchantGemOperationText.ImbueScopeNote));
        }

        // --- Preview -------------------------------------------------------------------------------------------------------

        [Test]
        public void AWeaponAndAnElementalGem_ShowTheResultTheEffectTheGoldAndTheConsumedGem_WithoutMutating()
        {
            _presentation.SelectMode(MerchantGemOperation.Imbuing);

            _presentation.SelectItem(1);
            _presentation.SelectItem(4);

            var model = _presentation.Current;
            Assert.That(model.PreviewLines, Is.EqualTo(new[]
            {
                "Resultado: Fuego",
                "Efecto: el elemento se aplica a todo el daño del golpe, sin daño adicional",
                "Costo: 350 Oro",
                "Se consume: Gema de Fuego",
                "La imbución dura hasta que la reemplaces o la pieza se destruya."
            }));
            Assert.That(model.Costs.Select(c => (c.Label, c.Required, c.Owned, c.Affordable)), Is.EqualTo(new[] { ("Oro", 350, 500, true) }));
            Assert.That(model.Subtitle, Does.EndWith("+ Gema de Fuego"));
            Assert.That(model.HasBlockReason, Is.False);
            Assert.That(model.CanPrimary, Is.True);
            Assert.That(model.CanCancel, Is.True);
            Assert.That(model.SelectedIsEquipped, Is.False);
            _fx.AssertUnchanged();
        }

        [Test]
        public void AShieldAndAnArmorPiece_ShowResistance()
        {
            _presentation.SelectMode(MerchantGemOperation.Imbuing);

            _presentation.SelectItem(0);
            _presentation.SelectItem(5);

            Assert.That(_presentation.Current.PreviewLines, Does.Contain("Efecto: +15% de resistencia a Hielo"));
            Assert.That(_presentation.Current.SelectedIsEquipped, Is.True);

            _presentation.SelectItem(2);
            Assert.That(_presentation.Current.PreviewLines, Does.Contain("Efecto: +15% de resistencia a Hielo"));
        }

        [Test]
        public void ReplacingAnImbuing_ShowsTheExplicitWarning_ForAShieldAndForAWeapon()
        {
            _presentation.SelectMode(MerchantGemOperation.Imbuing);

            _presentation.SelectItem(2);
            _presentation.SelectItem(4);
            Assert.That(_presentation.Current.PreviewLines, Is.EqualTo(new[]
            {
                "Resultado: Fuego",
                "Efecto: +15% de resistencia a Fuego",
                "Costo: 350 Oro",
                "Se consume: Gema de Fuego",
                "La imbución dura hasta que la reemplaces o la pieza se destruya.",
                "Advertencia: reemplaza la imbución de Hielo; se pierde su elemento sin devolución.",
            }));

            _presentation.SelectItem(3);
            _presentation.SelectItem(5);
            Assert.That(_presentation.Current.PreviewLines, Does.Contain(
                "Advertencia: reemplaza la imbución de Fuego; se pierde su elemento sin devolución."));
            Assert.That(_presentation.Current.PreviewLines, Does.Contain("Resultado: Hielo"));
        }

        [Test]
        public void NotEnoughGold_KeepsTheCostVisible_AndBlocksTheOperation()
        {
            _fx.SetCurrency(100);
            _presentation.SelectMode(MerchantGemOperation.Imbuing);

            _presentation.SelectItem(1);
            _presentation.SelectItem(6);

            var model = _presentation.Current;
            Assert.That(model.PreviewLines, Does.Contain("Costo: 350 Oro"));
            Assert.That(model.Costs.Select(c => (c.Required, c.Owned, c.Affordable)), Is.EqualTo(new[] { (350, 100, false) }));
            Assert.That(model.BlockReason, Is.EqualTo("Oro insuficiente: te faltan 250 Oro"));
            Assert.That(model.CanPrimary, Is.False);
        }

        [Test]
        public void OnSchemaFive_TheOperationIsBlockedWithTheMigrationMessage()
        {
            _fx.SetSchema(5);
            _presentation.SelectMode(MerchantGemOperation.Imbuing);

            _presentation.SelectItem(1);
            _presentation.SelectItem(4);

            Assert.That(_presentation.Current.BlockReason, Is.EqualTo(MerchantGemOperationText.FailureMessage("INVENTORY_MIGRATION_REQUIRED")));
            Assert.That(_presentation.Current.PreviewLines, Is.Empty, "no result is promised for an operation that cannot run");
            Assert.That(_presentation.Current.Costs, Is.Empty);
            Assert.That(_presentation.Current.CanPrimary, Is.False);
        }

        // --- Two-step confirmation, cancel, retry --------------------------------------------------------------------------

        [Test]
        public async Task Primary_AsksFirst_ThenConfirms_AndSendsExactlyOnce()
        {
            _presentation.SelectMode(MerchantGemOperation.Imbuing);
            _presentation.SelectItem(1);
            _presentation.SelectItem(4);

            await _presentation.PrimaryAsync();

            Assert.That(_presentation.Current.Primary, Is.EqualTo(MerchantGemViewModel.PrimaryAction.Confirm));
            Assert.That(_presentation.Current.PrimaryLabel, Is.EqualTo("Confirmar"));
            Assert.That(_presentation.Current.IsConfirming, Is.True);
            Assert.That(_presentation.Current.PreviewLines.Last(), Is.EqualTo("Confirma para continuar. Cancelar no cambia nada."));
            Assert.That(_presentation.Current.Rows.Where(r => r.IsSelected).Count(), Is.EqualTo(2));
            _fx.AssertUnchanged();

            var piece = _fx.Piece("rapier", ImbueFixture.RapierSlot);
            var imbued = new StashItem(piece.LootId, 1, ImbueFixture.RapierSlot, piece.Instance.WithImbue(new EquipmentImbue(ImbueElement.Fire)));
            _fx.Remote.Replies.Enqueue(ImbueRemote.Reply.Success(_fx.Result(
                loadout: _fx.Store.GetLoadout().Where(i => i.Slot != ImbueFixture.FireGemSlot && i.Slot != ImbueFixture.RapierSlot).Append(imbued),
                stash: _fx.Store.GetStash(), revision: 8, currency: 350)));
            await _presentation.PrimaryAsync();

            Assert.That(_fx.Remote.ImbueCalls, Is.EqualTo(1));
            Assert.That(_fx.Store.GetCurrency(), Is.EqualTo(350));
            Assert.That(_presentation.Current.Message, Is.EqualTo("Imbución aplicada; la gema se consumió."));
            Assert.That(_presentation.Current.Feedback, Is.EqualTo(UpgradeFeedbackKind.Success));
            Assert.That(_presentation.Current.Rows.Count(r => r.IsSelected), Is.Zero);
            Assert.That(_presentation.Current.Rows.Select(r => r.LootId), Has.None.EqualTo(ImbueFixture.FireGem), "the consumed gem leaves the list");
            Assert.That(_presentation.Current.Rows[1].Subtitle, Is.EqualTo("Imbución: Fuego (el elemento se aplica a todo el daño del golpe, sin daño adicional)"));
            Assert.That(_presentation.Current.Primary, Is.EqualTo(MerchantGemViewModel.PrimaryAction.Begin));
        }

        [Test]
        public async Task Cancel_FromTheConfirmation_ChangesNothing_AndASecondCancelClearsTheSelection()
        {
            _presentation.SelectMode(MerchantGemOperation.Imbuing);
            _presentation.SelectItem(1);
            _presentation.SelectItem(4);
            await _presentation.PrimaryAsync();

            _presentation.Cancel();

            Assert.That(_presentation.Current.IsConfirming, Is.False);
            Assert.That(_presentation.Current.Primary, Is.EqualTo(MerchantGemViewModel.PrimaryAction.Begin));
            Assert.That(_presentation.Current.Rows.Count(r => r.IsSelected), Is.EqualTo(2));
            _fx.AssertUnchanged();

            _presentation.Cancel();
            Assert.That(_presentation.Current.Rows.Count(r => r.IsSelected), Is.Zero);
            Assert.That(_presentation.Current.CanCancel, Is.False);
            _fx.AssertUnchanged();
        }

        [Test]
        public async Task AnUnconfirmedOutcome_OffersRetry_ThatResendsTheSameTransaction()
        {
            _presentation.SelectMode(MerchantGemOperation.Imbuing);
            _presentation.SelectItem(1);
            _presentation.SelectItem(4);
            await _presentation.PrimaryAsync();
            _fx.Remote.Replies.Enqueue(ImbueRemote.Reply.Crash());

            await _presentation.PrimaryAsync();

            Assert.That(_presentation.Current.Primary, Is.EqualTo(MerchantGemViewModel.PrimaryAction.Retry));
            Assert.That(_presentation.Current.PrimaryLabel, Is.EqualTo("Reintentar"));
            Assert.That(_presentation.Current.Message, Is.EqualTo(MerchantGemOperationText.UnconfirmedMessage));
            Assert.That(_presentation.Current.CanPrimary, Is.True);

            var piece = _fx.Piece("rapier", ImbueFixture.RapierSlot);
            var imbued = new StashItem(piece.LootId, 1, ImbueFixture.RapierSlot, piece.Instance.WithImbue(new EquipmentImbue(ImbueElement.Fire)));
            _fx.Remote.Replies.Enqueue(ImbueRemote.Reply.Success(_fx.Result(
                loadout: _fx.Store.GetLoadout().Where(i => i.Slot != ImbueFixture.FireGemSlot && i.Slot != ImbueFixture.RapierSlot).Append(imbued),
                stash: _fx.Store.GetStash(), revision: 8, currency: 350, alreadySecured: true)));
            await _presentation.PrimaryAsync();

            Assert.That(_fx.Remote.ImbueCalls, Is.EqualTo(2));
            Assert.That(_fx.Remote.Requests[1].transactionId, Is.EqualTo(_fx.Remote.Requests[0].transactionId));
            Assert.That(_fx.Store.GetCurrency(), Is.EqualTo(350));
        }

        [Test]
        public async Task WhileInFlight_NothingIsSelectableAndThePrimaryActionIsDisabled()
        {
            _presentation.SelectMode(MerchantGemOperation.Imbuing);
            _presentation.SelectItem(1);
            _presentation.SelectItem(4);
            await _presentation.PrimaryAsync();
            _fx.Remote.Gate = new TaskCompletionSource<bool>();
            _fx.Remote.Replies.Enqueue(ImbueRemote.Reply.Failure("INSTANCE_MISMATCH"));

            var inFlight = _presentation.PrimaryAsync();

            Assert.That(_presentation.Current.IsPending, Is.True);
            Assert.That(_presentation.Current.CanPrimary, Is.False);
            Assert.That(_presentation.Current.CanCancel, Is.False);
            Assert.That(_presentation.Current.Message, Is.EqualTo("Imbuyendo equipo…"));
            _presentation.SelectItem(2);
            _presentation.SelectMode(MerchantGemOperation.Removal);
            Assert.That(_presentation.Current.SelectedOperation, Is.EqualTo(MerchantGemOperation.Imbuing), "the mode is locked while in flight");
            Assert.That(_presentation.Current.Rows.Where(r => r.IsSelected).Select(r => r.LootId), Is.EqualTo(new[] { "rapier", ImbueFixture.FireGem }));

            _fx.Remote.Gate.SetResult(true);
            await inFlight;
            Assert.That(_fx.Remote.ImbueCalls, Is.EqualTo(1));
            Assert.That(_presentation.Current.Message, Is.EqualTo("El objeto ya no está disponible"));
        }

        [Test]
        public void SwitchingMode_DropsTheImbueSelection_AndGemRemovalStillRendersAsBefore()
        {
            _presentation.SelectMode(MerchantGemOperation.Imbuing);
            _presentation.SelectItem(1);
            _presentation.SelectItem(4);

            _presentation.SelectMode(MerchantGemOperation.Removal);

            Assert.That(_fx.Session.HasPiece || _fx.Session.HasGem, Is.False, "leaving a mode drops its selection");
            var model = _presentation.Current;
            Assert.That(model.SelectedOperation, Is.EqualTo(MerchantGemOperation.Removal));
            Assert.That(model.Title, Is.EqualTo("Destruir gemas"));
            Assert.That(model.Subtitle, Is.EqualTo(MerchantGemOperationText.SelectPieceHint));
            Assert.That(model.Rows, Is.Not.Empty);
            Assert.That(model.Rows.Select(r => r.LootId), Has.None.StartWith("GEM_"), "removal lists pieces, never the loose gems");
            Assert.That(model.Rows.Select(r => r.LootId), Has.None.EqualTo("magic_wand"));
            Assert.That(model.Costs, Is.Empty, "gem removal stays free");
        }

        [Test]
        public void Changed_IsRaisedWhenTheImbueSelectionChanges()
        {
            _presentation.SelectMode(MerchantGemOperation.Imbuing);
            int raised = 0;
            MerchantGemViewModel last = null;
            _presentation.Changed += model => { raised++; last = model; };

            _presentation.SelectItem(1);

            Assert.That(raised, Is.GreaterThan(0));
            Assert.That(last, Is.SameAs(_presentation.Current));
            Assert.That(last.Rows[1].IsSelected, Is.True);
        }

        // --- Fixture ---------------------------------------------------------------------------------------------------------

        private void Build()
        {
            _fx = new ImbueFixture();
            Rebuild();
        }

        /// <summary>A fresh presentation over the current profile (the view model follows session events, not raw profile edits).</summary>
        private void Rebuild()
        {
            _presentation?.Dispose();
            _pieces?.Dispose();
            _pieces = new TownGemPieceOperationSession(_fx.Store, _fx.Coordinator, _fx.Catalog, TownMerchantType.Blacksmith);
            _presentation = new TownGemOperationsPresentation(TownMerchantType.Blacksmith, null, _pieces, _fx.Catalog, _fx.Session);
        }
    }
}
#endif
