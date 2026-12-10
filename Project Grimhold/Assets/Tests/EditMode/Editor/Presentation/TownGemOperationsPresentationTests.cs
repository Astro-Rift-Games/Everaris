#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Grimhold.Backend;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using static Tests.EditMode.Presentation.TownGemFusionSessionTests;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// TASK-347 T3 (S5-S8): the Gemas tab view model per merchant: the modes it offers, the live preview with its warnings and
    /// block reasons, the explicit two-step confirmation, cancel without changes and the retry of an unconfirmed operation.
    /// </summary>
    public sealed class TownGemOperationsPresentationTests
    {
        private const string Fragment = "GEM_SWIFTNESS_FRAGMENT";
        private const string Shard = "GEM_SWIFTNESS_SHARD";
        private const string Tier3 = "GEM_SWIFTNESS_GEM";
        private const string Swiftness = "GEM_SWIFTNESS_PERFECT";
        private const string Fortitude = "GEM_FORTITUDE_PERFECT";
        private static readonly ProfileId Profile = new("49494949494949494949494949494949");

        private LootDefinitionCatalog _catalog;
        private InMemoryLocalProfileRepository _repository;
        private LocalProfileStore _store;
        private GameObject _services;
        private GemOperationRemote _remote;
        private StashTransferCoordinator _coordinator;
        private TownGemFusionSession _fusion;
        private TownGemPieceOperationSession _pieces;
        private TownGemImbueSession _imbue;
        private TownGemOperationsPresentation _presentation;
        private int _commits;

        [SetUp]
        public void SetUp()
        {
            _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>("Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
            Build(TownMerchantType.Arcanist);
        }

        [TearDown]
        public void TearDown()
        {
            _presentation?.Dispose();
            _fusion?.Dispose();
            _pieces?.Dispose();
            _imbue?.Dispose();
            if (_services != null) UnityEngine.Object.DestroyImmediate(_services);
        }

        // --- Modes per merchant (S8) -----------------------------------------------------------------------------------

        [Test]
        public void Arcanist_OffersFusionAndExtraction_StartingOnFusion()
        {
            var model = _presentation.Current;

            Assert.That(model.Modes.Select(m => (m.Operation, m.Label, m.IsSelected)), Is.EqualTo(new[]
            {
                (MerchantGemOperation.Fusion, "Fusión", true),
                (MerchantGemOperation.Extraction, "Extracción", false)
            }));
            Assert.That(model.Title, Is.EqualTo("Fusión de gemas"));
            Assert.That(model.Subtitle, Is.EqualTo("0/3 gemas seleccionadas"));
            Assert.That(model.PrimaryLabel, Is.EqualTo("Fusionar"));
            Assert.That(model.CanPrimary, Is.False);
            Assert.That(model.CanCancel, Is.False);
        }

        [Test]
        public void Blacksmith_OffersGemRemovalAndImbuing_OpensOnRemoval_AndIgnoresTheArcanistModes()
        {
            Build(TownMerchantType.Blacksmith);

            Assert.That(_presentation.Current.Modes.Select(m => m.Operation),
                Is.EqualTo(new[] { MerchantGemOperation.Removal, MerchantGemOperation.Imbuing }), "TASK-348: the Blacksmith now also imbues");
            Assert.That(_presentation.Current.Title, Is.EqualTo("Destruir gemas"));
            Assert.That(_presentation.Current.PrimaryLabel, Is.EqualTo("Destruir gemas"));

            _presentation.SelectMode(MerchantGemOperation.Fusion);
            _presentation.SelectMode(MerchantGemOperation.Extraction);
            Assert.That(_presentation.Current.SelectedOperation, Is.EqualTo(MerchantGemOperation.Removal));
        }

        [Test]
        public void AMerchantWithoutAGemTab_CannotCreateThePresentation() =>
            Assert.Throws<ArgumentOutOfRangeException>(() => new TownGemOperationsPresentation(TownMerchantType.General, _fusion, _pieces, _catalog));

        // --- Fusion ---------------------------------------------------------------------------------------------------

        [Test]
        public void Fusion_Rows_AreTheIdentifiedGems_AndSelectingThreeShowsThePreviewWithoutMutating()
        {
            Assert.That(_presentation.Current.Rows.Count, Is.EqualTo(7));
            Assert.That(_presentation.Current.Rows[0].Subtitle, Is.EqualTo("Inventario"));
            Assert.That(_presentation.Current.Rows[2].Subtitle, Is.EqualTo("Stash"));

            _presentation.SelectItem(0);
            _presentation.SelectItem(1);
            Assert.That(_presentation.Current.PreviewText, Is.EqualTo("Selecciona 1 gema más."));
            Assert.That(_presentation.Current.Rows.Count(r => r.IsSelected), Is.EqualTo(2));
            _presentation.SelectItem(2);

            var model = _presentation.Current;
            Assert.That(model.Subtitle, Is.EqualTo("3/3 gemas seleccionadas"));
            Assert.That(model.PreviewLines[0], Does.StartWith("Resultado: "));
            Assert.That(model.PreviewLines, Does.Contain("Costo: 50 Oro"));
            Assert.That(model.PreviewLines, Has.None.Contains("efecto secundario"));
            Assert.That(model.Costs.Select(c => (c.Label, c.Required, c.Owned, c.Affordable)), Is.EqualTo(new[] { ("Oro", 50, 500, true) }));
            Assert.That(model.HasBlockReason, Is.False);
            Assert.That(model.CanPrimary, Is.True);
            Assert.That(model.CanCancel, Is.True);
            AssertUnchanged();
        }

        [Test]
        public void Fusion_PreviewNamesTheThreeConsumedGems_ThenTheOriginRule_AndEndsWithTheWarning()
        {
            _presentation.SelectItem(0);
            _presentation.SelectItem(1);
            _presentation.SelectItem(2);

            var model = _presentation.Current;
            string consumed = model.PreviewLines.Single(l => l.StartsWith("Se consumen: "));
            foreach (var row in model.Rows.Where(r => r.IsSelected)) Assert.That(consumed, Does.Contain(row.Title));
            Assert.That(consumed, Is.EqualTo("Se consumen: " + string.Join(", ", model.Rows.Where(r => r.IsSelected).Select(r => r.Title))));
            Assert.That(model.PreviewLines, Does.Contain("La nueva gema es de Origen Pueblo y no da XP al extraerla."));
            Assert.That(model.PreviewLines.Last(), Is.EqualTo("Advertencia: las 3 gemas se consumen y no se pueden recuperar."));
        }

        [Test]
        public void Fusion_ThreeConventionalGems_Show15PercentSecondary()
        {
            SelectRows(Tier3);

            Assert.That(_presentation.Current.PreviewLines, Does.Contain("15% de probabilidad de obtener un efecto secundario"));
            Assert.That(_presentation.Current.PreviewLines, Does.Contain("Costo: 350 Oro"));
        }

        [Test]
        public void Fusion_MismatchedGems_ShowTheBlockReason_AndDisableThePrimaryAction()
        {
            _presentation.SelectItem(0);
            _presentation.SelectItem(1);
            _presentation.SelectItem(Row(Shard));

            var model = _presentation.Current;
            Assert.That(model.BlockReason, Is.EqualTo("Las 3 gemas deben ser del mismo tipo y tamaño"));
            Assert.That(model.CanPrimary, Is.False);
            Assert.That(model.Costs, Is.Empty);
        }

        // Audit C5: the irreversible consequence is the last thing read before confirming, so the confirm hint sits above the warnings.
        private static void AssertConfirmingHintSitsAboveTheWarnings(System.Collections.Generic.IReadOnlyList<string> lines)
        {
            int hint = lines.ToList().IndexOf("Confirma para continuar. Cancelar no cambia nada.");
            int firstWarning = lines.ToList().FindIndex(l => l.StartsWith("Advertencia:"));
            Assert.That(hint, Is.GreaterThanOrEqualTo(0), "the confirming state shows the hint");
            Assert.That(firstWarning, Is.GreaterThan(hint), "the warnings follow the hint");
            Assert.That(lines.Last(), Does.StartWith("Advertencia:"));
        }

        [Test]
        public async Task Fusion_PrimaryAsks_ThenConfirms_AndCancelBetweenChangesNothing()
        {
            SelectFragments();

            await _presentation.PrimaryAsync();

            var confirming = _presentation.Current;
            Assert.That(confirming.IsConfirming, Is.True);
            Assert.That(confirming.Primary, Is.EqualTo(MerchantGemViewModel.PrimaryAction.Confirm));
            Assert.That(confirming.PrimaryLabel, Is.EqualTo("Confirmar"));
            AssertConfirmingHintSitsAboveTheWarnings(confirming.PreviewLines);
            Assert.That(_remote.FuseCalls, Is.Zero, "the first click only previews");

            _presentation.Cancel();
            Assert.That(_presentation.Current.IsConfirming, Is.False);
            Assert.That(_presentation.Current.PrimaryLabel, Is.EqualTo("Fusionar"));
            Assert.That(_remote.FuseCalls, Is.Zero);
            AssertUnchanged();

            await _presentation.PrimaryAsync();
            _remote.Replies.Enqueue(GemOperationRemote.Reply.Success(new GemOperationResult
            {
                revision = 8, currency = 450, loadout = Data(new[] { Gem(Shard, 0, 0x90) }),
                stash = Data(_store.GetStash().Where(i => i.Slot != 10))
            }));
            await _presentation.PrimaryAsync();

            Assert.That(_remote.FuseCalls, Is.EqualTo(1));
            Assert.That(_presentation.Current.Message, Is.EqualTo("Fusión completada: la gema nueva está en tu Inventario."));
            Assert.That(_presentation.Current.Feedback, Is.EqualTo(UpgradeFeedbackKind.Success));
            Assert.That(_presentation.Current.Subtitle, Is.EqualTo("0/3 gemas seleccionadas"));
        }

        [Test]
        public async Task Fusion_AnUnconfirmedOutcome_OffersRetry_ThatResendsTheSameTransaction()
        {
            SelectFragments();
            await _presentation.PrimaryAsync();
            _remote.Replies.Enqueue(GemOperationRemote.Reply.Crash());

            await _presentation.PrimaryAsync();

            var model = _presentation.Current;
            Assert.That(model.Primary, Is.EqualTo(MerchantGemViewModel.PrimaryAction.Retry));
            Assert.That(model.PrimaryLabel, Is.EqualTo("Reintentar"));
            Assert.That(model.CanPrimary, Is.True);
            Assert.That(model.Feedback, Is.EqualTo(UpgradeFeedbackKind.Error));

            _remote.Replies.Enqueue(GemOperationRemote.Reply.Failure("INSTANCE_MISMATCH"));
            await _presentation.PrimaryAsync();
            Assert.That(_remote.FuseRequests.Select(r => r.transactionId).Distinct().Count(), Is.EqualTo(1), "the retry reuses the transaction id");
            Assert.That(_presentation.Current.Primary, Is.EqualTo(MerchantGemViewModel.PrimaryAction.Begin), "a definitive rejection ends the retry");
        }

        [Test]
        public async Task Pending_BlocksSelectionModeChangesAndTheActionButtons()
        {
            SelectFragments();
            await _presentation.PrimaryAsync();
            _remote.Gate = new TaskCompletionSource<bool>();
            _remote.Replies.Enqueue(GemOperationRemote.Reply.Failure("INSTANCE_MISMATCH"));

            var inFlight = _presentation.PrimaryAsync();

            var model = _presentation.Current;
            Assert.That(model.IsPending, Is.True);
            Assert.That(model.CanPrimary, Is.False);
            Assert.That(model.CanCancel, Is.False);
            Assert.That(model.Message, Is.EqualTo("Fusionando gemas…"));
            Assert.That(model.Feedback, Is.EqualTo(UpgradeFeedbackKind.Progress));
            _presentation.SelectMode(MerchantGemOperation.Extraction);
            _presentation.SelectItem(5);
            _presentation.Cancel();
            Assert.That(_presentation.Current.SelectedOperation, Is.EqualTo(MerchantGemOperation.Fusion));
            Assert.That(_remote.FuseCalls, Is.EqualTo(1));

            _remote.Gate.SetResult(true);
            await inFlight;
            Assert.That(_presentation.Current.IsPending, Is.False);
        }

        // --- Extraction and removal -----------------------------------------------------------------------------------

        [Test]
        public void Extraction_Preview_WarnsThatTheEquipmentIsDestroyed_AndRecoversTheGems()
        {
            _presentation.SelectMode(MerchantGemOperation.Extraction);
            Assert.That(_presentation.Current.Title, Is.EqualTo("Extracción"));
            Assert.That(_presentation.Current.Rows.Count, Is.EqualTo(1));
            Assert.That(_presentation.Current.PreviewText, Is.EqualTo(MerchantGemOperationText.SelectPieceHint));

            _presentation.SelectItem(0);

            var model = _presentation.Current;
            Assert.That(model.PreviewLines, Is.EqualTo(new[]
            {
                "Recuperas 2 gemas en el Inventario, con sus efectos y registros.",
                "Operación gratuita.",
                "Advertencia: el equipo se destruye, incluidos escalados e imbución.",
                "Advertencia: el equipo destruido no se puede recuperar."
            }));
            Assert.That(model.PrimaryLabel, Is.EqualTo("Extraer gemas"));
            Assert.That(model.CanPrimary, Is.True);
            Assert.That(model.Rows[0].IsSelected, Is.True);
            Assert.That(model.Costs, Is.Empty);
            AssertUnchanged();
        }

        [Test]
        public void Extraction_WithoutRoom_ShowsTheBlockReason_AndDisablesThePrimaryAction()
        {
            var next = _repository.Snapshot.Clone();
            for (int slot = 0; slot < LocalProfileSnapshot.MaxLoadoutSlots; slot++)
                if (next.Loadout.All(i => i.Slot != slot)) next.Loadout.Add(new StashItem(new LootId("RES_BLACK_IRON"), 1, slot));
            Assert.That(_repository.TrySave(next, out string error), Is.True, error);
            _presentation.SelectMode(MerchantGemOperation.Extraction);

            _presentation.SelectItem(0);

            Assert.That(_presentation.Current.BlockReason, Is.EqualTo("Inventario lleno: libera espacio en el Inventario para recuperar las gemas (necesitas 2 espacios, hay 1 libres)."));
            Assert.That(_presentation.Current.CanPrimary, Is.False);
        }

        [Test]
        public void Extraction_WithoutRoom_MarksTheRowUnavailable_AndNamesTheReasonInItsTooltip()
        {
            var next = _repository.Snapshot.Clone();
            for (int slot = 0; slot < LocalProfileSnapshot.MaxLoadoutSlots; slot++)
                if (next.Loadout.All(i => i.Slot != slot)) next.Loadout.Add(new StashItem(new LootId("RES_BLACK_IRON"), 1, slot));
            Assert.That(_repository.TrySave(next, out string error), Is.True, error);
            _presentation.SelectMode(MerchantGemOperation.Extraction);

            MerchantUpgradeRowViewModel row = _presentation.Current.Rows[0];

            Assert.That(row.IsAvailable, Is.False);
            Assert.That(row.AvailabilityLabel, Is.EqualTo("No disponible\nInventario lleno: libera espacio en el Inventario para recuperar las gemas (necesitas 2 espacios, hay 1 libres)."));
            Assert.That(row.TooltipBody, Does.EndWith(row.AvailabilityLabel));
        }

        [Test]
        public void Extraction_WithRoom_KeepsTheRowAvailable_WithoutAReason()
        {
            _presentation.SelectMode(MerchantGemOperation.Extraction);

            MerchantUpgradeRowViewModel row = _presentation.Current.Rows[0];

            Assert.That(row.IsAvailable, Is.True);
            Assert.That(row.AvailabilityLabel, Is.EqualTo("Disponible"));
        }

        [Test]
        public async Task Extraction_ConfirmFlow_SendsOnce_AndTheRowLeavesTheList()
        {
            _presentation.SelectMode(MerchantGemOperation.Extraction);
            _presentation.SelectItem(0);
            await _presentation.PrimaryAsync();
            Assert.That(_presentation.Current.Primary, Is.EqualTo(MerchantGemViewModel.PrimaryAction.Confirm));
            AssertConfirmingHintSitsAboveTheWarnings(_presentation.Current.PreviewLines);
            var rapier =_store.GetLoadout().Single(i => i.Instance != null);
            _remote.Replies.Enqueue(GemOperationRemote.Reply.Success(new GemOperationResult
            {
                revision = 8, loadout = Data(new[] { Gem(Swiftness, 2, 0x201), Gem(Swiftness, 3, 0x202) }.Concat(_store.GetLoadout().Where(i => i.Instance == null))),
                stash = Data(_store.GetStash())
            }));

            await _presentation.PrimaryAsync();

            Assert.That(_remote.ExtractCalls, Is.EqualTo(1));
            Assert.That(_remote.PieceRequests[0].instanceId, Is.EqualTo(rapier.Instance.InstanceId));
            Assert.That(_presentation.Current.Rows, Is.Empty);
            Assert.That(_presentation.Current.Message, Is.EqualTo("Gemas recuperadas en el Inventario; el equipo se destruyó."));
            Assert.That(_presentation.Current.PreviewText, Is.EqualTo(MerchantGemOperationText.NoPiecesHint));
        }

        [Test]
        public void Removal_Preview_SaysHowManyGemsAreDestroyed_AndThatTheEquipmentIsKept()
        {
            Build(TownMerchantType.Blacksmith);

            _presentation.SelectItem(0);

            Assert.That(_presentation.Current.PreviewLines, Is.EqualTo(new[]
            {
                "Se destruirán 2 gemas instaladas; el equipo se conserva",
                "Operación gratuita.",
                "Advertencia: las gemas destruidas no se pueden recuperar."
            }));
            Assert.That(_catalog.TryGet("rapier", out var rapier), Is.True);
            Assert.That(_presentation.Current.Subtitle, Is.EqualTo(rapier.DisplayName), "the selected piece is named");
            Assert.That(_presentation.Current.CanPrimary, Is.True);
        }

        [Test]
        public void SwitchingMode_DropsTheSelectionOfTheOtherOperation()
        {
            _presentation.SelectItem(0);
            Assert.That(_fusion.SelectedCount, Is.EqualTo(1));

            _presentation.SelectMode(MerchantGemOperation.Extraction);
            _presentation.SelectItem(0);
            _presentation.SelectMode(MerchantGemOperation.Fusion);

            Assert.That(_fusion.SelectedCount, Is.Zero);
            Assert.That(_pieces.HasSelection, Is.False, "leaving a mode drops its selection too");
            Assert.That(_presentation.Current.SelectedOperation, Is.EqualTo(MerchantGemOperation.Fusion));
            AssertUnchanged();
        }

        [Test]
        public void Changed_IsRaisedWhenTheSelectionChanges()
        {
            int raised = 0;
            MerchantGemViewModel last = null;
            _presentation.Changed += model => { raised++; last = model; };

            _presentation.SelectItem(0);

            Assert.That(raised, Is.GreaterThan(0));
            Assert.That(last, Is.SameAs(_presentation.Current));
            Assert.That(last.Rows[0].IsSelected, Is.True);
        }

        // --- Fixture --------------------------------------------------------------------------------------------------

        private void Build(TownMerchantType merchant)
        {
            _presentation?.Dispose();
            _fusion?.Dispose();
            _pieces?.Dispose();
            _imbue?.Dispose();
            if (_services != null) UnityEngine.Object.DestroyImmediate(_services);
            _repository = new InMemoryLocalProfileRepository();
            Assert.That(_repository.Initialize(Profile, _catalog), Is.True);
            var next = _repository.Snapshot.Clone();
            next.InventorySchemaVersion = 5;
            next.RemoteRevision = 7;
            next.Currency = 500;
            next.Loadout.Add(Gem(Fragment, 0, 0x10));
            next.Loadout.Add(Gem(Fragment, 1, 0x11));
            next.Loadout.Add(new StashItem(new LootId("rapier"), 1, 4, Rapier(0x101, Swiftness, Fortitude)));
            next.Stash.Add(Gem(Fragment, 10, 0x12));
            next.Stash.Add(Gem(Shard, 11, 0x13));
            next.Stash.Add(Gem(Tier3, 18, 0x1A));
            next.Stash.Add(Gem(Tier3, 19, 0x1B));
            next.Stash.Add(Gem(Tier3, 20, 0x1C));
            Assert.That(_repository.TrySave(next, out string error), Is.True, error);
            _store = new LocalProfileStore(_repository, Profile, _catalog);
            _services = new GameObject("Gem presentation test services");
            var stash = _services.AddComponent<InMemoryPlayerStashService>(); stash.Initialize(_store);
            var loadout = _services.AddComponent<InMemoryPlayerLoadoutService>(); loadout.Initialize(_store);
            _remote = new GemOperationRemote();
            _coordinator = new StashTransferCoordinator(Profile, stash, loadout, _remote, new FakeReconcile());
            _fusion = merchant == TownMerchantType.Arcanist ? new TownGemFusionSession(_store, _coordinator) : null;
            _pieces = new TownGemPieceOperationSession(_store, _coordinator, _catalog, merchant);
            _imbue = merchant == TownMerchantType.Blacksmith ? new TownGemImbueSession(_store, _coordinator, _catalog) : null;
            _presentation = new TownGemOperationsPresentation(merchant, _fusion, _pieces, _catalog, _imbue);
            _commits = 0;
            _store.ProfileCommitted += _ => _commits++;
        }

        private EquipmentInstance Rapier(int n, params string[] gems)
        {
            Assert.That(_catalog.TryGet("rapier", out var definition), Is.True);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, 2, out var set, out string error), Is.True, error);
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, definition.WeaponDefinition.NaturalScalingAttribute, set, out var modifiers, out error),
                Is.True, error);
            var piece = new EquipmentInstance(Hex(n), modifiers);
            for (int i = 0; i < gems.Length; i++)
            {
                Assert.That(_catalog.TryGet(gems[i], out var gem), Is.True);
                Assert.That(GemInstance.TryCreate(Hex(0x300 + i), GemOrigin.Town, GemType.None, out var identity, out error), Is.True, error);
                Assert.That(piece.TryInstallGem(gem, identity, out piece, out var failure), Is.True, failure.ToString());
            }
            return piece;
        }

        /// <summary>Index of the first row whose gem has the loot id.</summary>
        private int Row(string lootId) => _presentation.Current.Rows.ToList().FindIndex(r => r.LootId == lootId);

        private void SelectFragments()
        {
            _presentation.SelectItem(0);
            _presentation.SelectItem(1);
            _presentation.SelectItem(2);
        }

        /// <summary>Selects the rows of one loot id (three Stash gems of that kind).</summary>
        private void SelectRows(string lootId)
        {
            var rows = _presentation.Current.Rows;
            for (int i = 0; i < rows.Count; i++)
                if (rows[i].LootId == lootId) _presentation.SelectItem(i);
        }

        private void AssertUnchanged()
        {
            Assert.That(_store.RemoteRevision, Is.EqualTo(7));
            Assert.That(_store.GetCurrency(), Is.EqualTo(500));
            Assert.That(_commits, Is.Zero);
            Assert.That(_remote.FuseCalls + _remote.ExtractCalls + _remote.RemoveCalls, Is.Zero, "nothing is sent before the explicit confirmation");
        }
    }
}
#endif
