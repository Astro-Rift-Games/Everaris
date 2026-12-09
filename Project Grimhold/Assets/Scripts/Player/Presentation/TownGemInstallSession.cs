using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Grimhold.Backend;

/// <summary>Screen-local irreversible intention; the shared queue and Store own confirmed persistence.</summary>
public sealed class TownGemInstallSession : IDisposable
{
    private const string ElementalCode = "GEM_ELEMENTAL";

    /// <summary>
    /// Shown, in Town and in the Raid, when an elemental gem is offered to a piece: it exists and is valid, it is simply not socketed
    /// (Doc 25 sections 2 and 10).
    /// </summary>
    public const string ElementalNotSocketedMessage =
        "Las gemas elementales no se engarzan: el Herrero las usa para imbuir equipamiento.";

    private readonly LocalProfileStore _store;
    private readonly StashTransferCoordinator _coordinator;
    private readonly LootDefinitionCatalog _catalog;
    private InventoryList _gemList;
    private int _gemSlot;
    private int _revision;
    private bool _targetIsWeapon = true;
    private bool _disposed;
    public event Action Changed;
    public bool IsSelecting { get; private set; }
    public bool IsConfirming { get; private set; }
    private bool _isPending;
    public bool IsPending
    {
        get => _isPending || _coordinator?.HasGemInstallPending == true;
        private set => _isPending = value;
    }
    public bool LocksMutations => IsSelecting || IsConfirming || IsPending;
    private string _message;
    public string Message
    {
        get => IsPending ? "Incrustando gema…" : _message;
        private set => _message = value;
    }
    public string Confirmation { get; private set; }
    public InstallGemRequest Request { get; private set; }

    private GemInstallPreview _preview;
    private bool _hasResult;
    private UpgradeFeedbackKind _resultKind;
    private string _resultMessage;

    /// <summary>An outcome (success or error) is waiting for the player to close the modal. It never locks the inventory.</summary>
    public bool HasResult => _hasResult;

    /// <summary>What the modal shows now: the preview, the in-flight request, or the outcome until it is dismissed.</summary>
    public GemInstallViewModel ViewModel
    {
        get
        {
            if (_preview == null) return GemInstallViewModel.Hidden;
            if (IsPending) return GemInstallViewModel.ForPending(_preview, Message);
            if (IsConfirming) return GemInstallViewModel.ForPreview(_preview);
            return _hasResult ? GemInstallViewModel.ForResult(_preview, _resultKind, _resultMessage) : GemInstallViewModel.Hidden;
        }
    }

    /// <summary>Closes the outcome the modal is showing and returns to the inventory; nothing else changes.</summary>
    public void DismissResult()
    {
        if (!_hasResult || IsPending) return;
        ClearOutcome();
        Message = null;
        Changed?.Invoke();
    }

    public TownGemInstallSession(LocalProfileStore store, StashTransferCoordinator coordinator, LootDefinitionCatalog catalog)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _coordinator = coordinator;
        _catalog = catalog;
        _store.ProfileCommitted += OnCommitted;
        if (_coordinator != null) _coordinator.GemInstallPendingChanged += OnPendingChanged;
    }

    public bool Begin(InventoryList list, int slot)
    {
        if (_disposed || IsPending) return false;
        if (!Available()) return false;
        StashItem gem = Read(list, slot);
        if (!gem.IsValid || !Resolve(gem.LootId, out var definition)) return Reject("GEM_NOT_AVAILABLE");
        if (!definition.IsSocketableGem) return Reject(UnsocketableCode(definition));
        ClearOutcome();
        _gemList = list;
        _gemSlot = slot;
        _revision = _store.RemoteRevision;
        _targetIsWeapon = true;
        IsSelecting = true;
        IsConfirming = false;
        Message = "Selecciona una pieza de equipo para incrustar la gema";
        Changed?.Invoke();
        return true;
    }

    public bool CanTarget(InventoryList list, int slot) =>
        IsSelecting && _store.RemoteRevision == _revision && TryGetPiece(list, slot, out _, out _, out _) &&
        Evaluate(list, slot, out _, out _, out _, out _) == null;

    public bool Choose(InventoryList list, int slot)
    {
        if (!IsSelecting || IsPending) return false;
        if (!Available()) return false;
        if (_store.RemoteRevision != _revision) return Reject("REVISION_CONFLICT");
        if (!TryGetPiece(list, slot, out _, out _, out var kind)) return false;
        _targetIsWeapon = kind == GemSocketPieceKind.Weapon;
        string failure = Evaluate(list, slot, out var piece, out var pieceDefinition, out var gemDefinition, out var installed);
        if (failure != null) return Reject(failure);
        var gem = Read(_gemList, _gemSlot);
        Request = new InstallGemRequest
        {
            transactionId = Guid.NewGuid().ToString("N"), weaponList = list, weaponSlot = slot,
            instanceId = piece.Instance.InstanceId, gemList = _gemList, gemSlot = _gemSlot,
            gemLootId = gem.LootId.Value, gemInstanceId = gem.GemInstance.InstanceId, expectedRevision = _revision
        };
        Confirmation = $"¿Incrustar {gemDefinition.DisplayName} en {pieceDefinition.DisplayName}? Es permanente.";
        GemSocketCompatibilityRules.TryGetEffectCategory(gemDefinition.GemDefinition.Type, out var category);
        _preview = GemInstallPreview.Create(gemDefinition.DisplayName, category, pieceDefinition.DisplayName,
            GemInstallSocketCounter.CountOccupied(piece.Instance), GemInstallSocketCounter.CountOccupied(installed), installed.GemSocketCount);
        IsSelecting = false;
        IsConfirming = true;
        Message = null;
        Changed?.Invoke();
        return true;
    }

    /// <summary>True consumes gem-on-piece gestures even when rejected; all other drops fall through.</summary>
    public bool Drop(InventoryList gemList, int gemSlot, InventoryList weaponList, int weaponSlot)
    {
        var gem = Read(gemList, gemSlot);
        var piece = Read(weaponList, weaponSlot);
        if (!Resolve(gem.LootId, out var definition) || !(definition.IsSocketableGem || IsElemental(definition)) ||
            !Resolve(piece.LootId, out var target) || !GemSocketRules.TryGetPieceKind(target.Category, out _)) return false;
        if (LocksMutations) return true;
        // The player meant to socket: an elemental gem is told why it cannot be, never ignored.
        if (!definition.IsSocketableGem)
        {
            Reject(ElementalCode);
            return true;
        }
        if (Begin(gemList, gemSlot)) Choose(weaponList, weaponSlot);
        return true;
    }

    public void Cancel()
    {
        if (IsPending) return;
        IsSelecting = IsConfirming = false;
        Message = Confirmation = null;
        Request = default;
        ClearOutcome();
        Changed?.Invoke();
    }

    public async Task ConfirmAsync()
    {
        if (_disposed || !IsConfirming || IsPending) return;
        IsPending = true;
        IsConfirming = false;
        Message = "Incrustando gema…";
        Changed?.Invoke();
        try
        {
            var result = _coordinator != null
                ? await _coordinator.InstallGemAsync(Request, _store) : StashTransferOutcome.Unavailable();
            string outcome = result.IsSuccess ? "Gema incrustada" : FailureMessage(result.RemoteErrorCode, _targetIsWeapon);
            Message = outcome;
            ShowResult(result.IsSuccess ? UpgradeFeedbackKind.Success : UpgradeFeedbackKind.Error, outcome);
            if (result.IsSuccess)
            {
                TownMissionProgressReporter.TryReportTownActivity(
                    _store,
                    TownMissionActivityTargets.GemOperation,
                    $"install:{Request.transactionId}");
            }
        }
        finally
        {
            IsPending = IsConfirming = IsSelecting = false;
            if (!_disposed) Changed?.Invoke();
        }
    }

    private bool Available()
    {
        if (!_store.IsAvailable || !ApplicationStashServiceBootstrapper.IsInstanceSchema(_store.InventorySchemaVersion) || _store.RequiresEquipmentHydration)
            return Reject("INVENTORY_MIGRATION_REQUIRED");
        return _store.PendingReservation == null || Reject("RESERVATION_PENDING");
    }
    /// <summary>A single equipment unit with a durable identity whose category can hold gem sockets (stash or loadout only).</summary>
    private bool TryGetPiece(InventoryList list, int slot, out StashItem item, out LootDefinition definition, out GemSocketPieceKind kind)
    {
        kind = default;
        definition = null;
        item = Read(list, slot);
        return item.IsValid && item.Amount == 1 && item.Instance?.HasIdentity == true && Resolve(item.LootId, out definition) &&
            GemSocketRules.TryGetPieceKind(definition.Category, out kind) &&
            (kind != GemSocketPieceKind.Weapon || definition.WeaponDefinition != null);
    }

    /// <summary>
    /// Why the selected gem cannot go into the piece at the address (a failure code for <see cref="FailureMessage"/>), or null
    /// when it can. Order: gem, schema (a non-weapon piece needs schema 5), compatibility, then a free socket.
    /// </summary>
    private string Evaluate(InventoryList list, int slot, out StashItem piece, out LootDefinition pieceDefinition,
        out LootDefinition gemDefinition, out EquipmentInstance installed)
    {
        gemDefinition = null;
        installed = null;
        if (!TryGetPiece(list, slot, out piece, out pieceDefinition, out var kind)) return "INSTANCE_MISMATCH";
        var gem = Read(_gemList, _gemSlot);
        if (!Resolve(gem.LootId, out gemDefinition)) return "GEM_NOT_AVAILABLE";
        if (!gemDefinition.IsSocketableGem) return UnsocketableCode(gemDefinition);
        if (kind != GemSocketPieceKind.Weapon && _store.InventorySchemaVersion < ApplicationStashServiceBootstrapper.GemSocketsSchemaVersion)
            return "INVENTORY_MIGRATION_REQUIRED";
        if (!GemSocketCompatibilityRules.CanSocket(gemDefinition.GemDefinition.Type, kind)) return "GEM_INCOMPATIBLE";
        return piece.Instance.TryInstallGem(gemDefinition, gem.GemInstance, out installed, out var failure) ? null :
            failure == WeaponGemInstallFailure.NotAGem ? "GEM_NOT_AVAILABLE" : "GEM_NO_EMPTY_SOCKET";
    }
    /// <summary>Why a resolved item that is not a socketable gem is refused: an elemental gem exists, anything else is not available.</summary>
    private static string UnsocketableCode(LootDefinition definition) =>
        IsElemental(definition) ? ElementalCode : "GEM_NOT_AVAILABLE";

    /// <summary>An elemental gem: a valid gem of the family consumed for imbuing, never socketed.</summary>
    public static bool IsElemental(LootDefinition definition) =>
        definition != null && definition.GemDefinition != null && definition.GemDefinition.Family == GemFamily.Elemental;

    private bool Resolve(LootId id, out LootDefinition definition)
    {
        definition = null;
        return id.IsValid && _catalog != null && _catalog.TryGet(id.Value, out definition);
    }
    private StashItem Read(InventoryList list, int slot)
    {
        IReadOnlyList<StashItem> items = list == InventoryList.Stash ? _store.GetStash() :
            list == InventoryList.Loadout ? _store.GetLoadout() : null;
        if (items != null) foreach (var item in items) if (item.Slot == slot) return item;
        return default;
    }
    private bool Reject(string code)
    {
        bool modalOpen = IsConfirming;
        IsSelecting = IsConfirming = false;
        Message = FailureMessage(code, _targetIsWeapon);
        // A rejection before the preview is only a toast; one that closes an open preview is shown in the modal instead of vanishing.
        if (modalOpen) ShowResult(UpgradeFeedbackKind.Error, Message);
        else ClearOutcome();
        Changed?.Invoke();
        return false;
    }
    private void OnPendingChanged()
    {
        if (!_isPending && _coordinator.HasGemInstallPending)
        {
            IsSelecting = IsConfirming = false;
            Request = default;
            Confirmation = null;
            ClearOutcome();
        }
        Changed?.Invoke();
    }
    private void OnCommitted(ProfileId profile)
    {
        if (profile == _store.ProfileId && !IsPending && (IsSelecting || IsConfirming)) Reject("REVISION_CONFLICT");
    }
    private void ShowResult(UpgradeFeedbackKind kind, string message)
    {
        _hasResult = _preview != null;
        _resultKind = kind;
        _resultMessage = message;
    }

    private void ClearOutcome()
    {
        _preview = null;
        _hasResult = false;
        _resultKind = UpgradeFeedbackKind.None;
        _resultMessage = null;
    }

    /// <summary>Spanish feedback for a rejection; <paramref name="weapon"/> false names a piece instead of an arma.</summary>
    public static string FailureMessage(string code, bool weapon = true) => code switch
    {
        "INSTANCE_MISMATCH" => weapon ? "El arma ya no está disponible" : "La pieza ya no está disponible",
        "GEM_NOT_AVAILABLE" => "La gema ya no está disponible",
        ElementalCode => ElementalNotSocketedMessage,
        "GEM_NOT_SOCKETABLE" => "Esta gema no se puede incrustar",
        "GEM_INCOMPATIBLE" => "Esta gema no es compatible con esta pieza",
        "GEM_NO_SOCKETS" or "GEM_NO_EMPTY_SOCKET" => weapon ? "Esta arma no tiene ranuras libres" : "Esta pieza no tiene ranuras libres",
        "REVISION_CONFLICT" => "El inventario cambió. Vuelve a intentarlo",
        "RESERVATION_PENDING" => "No se puede modificar el inventario mientras hay una reserva de Raid pendiente",
        "INVENTORY_MIGRATION_REQUIRED" => "El inventario debe sincronizarse antes de incrustar gemas",
        _ => "No se pudo incrustar la gema"
    };
    public void Dispose()
    {
        _disposed = true;
        _store.ProfileCommitted -= OnCommitted;
        if (_coordinator != null) _coordinator.GemInstallPendingChanged -= OnPendingChanged;
        Changed = null;
    }
}
