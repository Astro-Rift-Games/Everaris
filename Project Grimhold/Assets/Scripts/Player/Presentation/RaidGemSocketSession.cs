using System;

/// <summary>
/// Screen-local state of one Raid socketing intention (TASK-344 T6b): the open preview and confirm window. The pending action of
/// Doc 25 section 6 ("el daño cancela una acción pendiente") is this open window: damage received while it is open closes it and
/// sends nothing; confirming sends one request that State Authority validates (immobile, five seconds out of combat, the piece
/// and gem still as previewed) and installs immediately; cancelling changes nothing (S6). It owns no inventory state: the backpack
/// and the record stay in <see cref="PlayerLootReceiver"/>.
/// </summary>
public sealed class RaidGemSocketSession : IDisposable
{
    private readonly PlayerLootReceiver _receiver;
    private readonly LootDefinitionCatalog _catalog;
    private RaidGemSocketRequest _request;
    private int _damageTickAtOpen;
    private bool _isPending;
    private bool _disposed;
    private GemInstallPreview _preview;
    private bool _hasResult;
    private UpgradeFeedbackKind _resultKind;
    private string _resultMessage;
    private const string PendingMessage = "Engarzando gema…";

    public event Action Changed;

    /// <summary>
    /// The player tried to socket and it did not happen: a rejected drop, damage or a stale preview closing the window, or a refused or
    /// failed request. Carries the same text as <see cref="Message"/>. Raised whether or not the inventory is open, so the HUD can show
    /// it as a notice; a plain cancel and a success never raise it.
    /// </summary>
    public event Action<string> Rejected;

    /// <summary>
    /// State Authority resolved the request WITHOUT failure: the gem is installed in the backpack piece at the slot (target slot, gem type).
    /// The only trigger of the socketing ceremony; a drop, a cancel, a rejection or a failure never raises it.
    /// </summary>
    public event Action<int, GemType> Socketed;

    /// <summary>The preview and confirm window is open.</summary>
    public bool IsConfirming { get; private set; }

    /// <summary>A confirmed request is waiting for State Authority's answer.</summary>
    public bool IsPending => _isPending || _receiver != null && _receiver.HasSocketRequestInFlight;

    public bool LocksMutations => IsConfirming || IsPending;
    public string Confirmation { get; private set; }
    public string Message { get; private set; }

    /// <summary>An outcome (success or error) is waiting for the player to close the modal. It never locks the backpack.</summary>
    public bool HasResult => _hasResult;

    /// <summary>What the modal shows now: the preview, the in-flight request, or the outcome until it is dismissed.</summary>
    public GemInstallViewModel ViewModel
    {
        get
        {
            if (_preview == null) return GemInstallViewModel.Hidden;
            if (IsPending) return GemInstallViewModel.ForPending(_preview, Message ?? PendingMessage);
            if (IsConfirming) return GemInstallViewModel.ForPreview(_preview);
            return _hasResult ? GemInstallViewModel.ForResult(_preview, _resultKind, _resultMessage) : GemInstallViewModel.Hidden;
        }
    }

    public RaidGemSocketSession(PlayerLootReceiver receiver, LootDefinitionCatalog catalog)
    {
        _receiver = receiver != null ? receiver : throw new ArgumentNullException(nameof(receiver));
        _catalog = catalog != null ? catalog : throw new ArgumentNullException(nameof(catalog));
        _receiver.GemSocketResolved += OnResolved;
    }

    /// <summary>
    /// A gem dropped on an equipment piece of the backpack. True consumes the gesture even when it is rejected here (the player
    /// meant to socket); false lets every other drop fall through. The preview opens only when the pair can be socketed.
    /// </summary>
    public bool Drop(int gemSlot, LootId draggedGem, int targetSlot)
    {
        if (_disposed || !TryRead(gemSlot, out LootInventorySlot gemInventory, out LootDefinition gem, out _) ||
            !(gem.IsSocketableGem || TownGemInstallSession.IsElemental(gem)) || gem.LootId != draggedGem || gemSlot == targetSlot ||
            !TryRead(targetSlot, out LootInventorySlot targetInventory, out LootDefinition target, out EquipmentUnitNetworkData record) ||
            !GemSocketRules.TryGetPieceKind(target.Category, out _)) return false;
        if (LocksMutations) return true;
        ClearOutcome();
        // The player meant to socket: an elemental gem is told why it cannot be, never ignored.
        if (!gem.IsSocketableGem) return Reject(TownGemInstallSession.ElementalNotSocketedMessage);

        RaidGemSocketFailure plan = RaidGemSocketRules.TryPlan(gem, target, record, _catalog, out EquipmentUnitNetworkData installed);
        if (plan != RaidGemSocketFailure.None) return Reject(FailureMessage(plan, ContextFor(gem, target, record)));
        _request = new RaidGemSocketRequest(gemSlot, targetSlot, gemInventory.CatalogIndex, targetInventory.CatalogIndex,
            record, _receiver.Revision);
        _damageTickAtOpen = _receiver.LastDamageTickPlusOne;
        Confirmation = $"¿Engarzar {gem.DisplayName} en {target.DisplayName}? Es permanente.";
        _preview = BuildPreview(gem, target, record, installed);
        Message = null;
        IsConfirming = true;
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Polled every frame by the presenter on every peer. Damage received while the window is open (the replicated last-damage tick
    /// moved) closes it and installs nothing; so does a change of the previewed slots.
    /// </summary>
    public void Observe()
    {
        if (_disposed || !IsConfirming) return;
        if (_receiver.LastDamageTickPlusOne != _damageTickAtOpen)
        {
            Close(DamageCancelledMessage);
            return;
        }

        if (!StillPreviewed()) Close(FailureMessage(RaidGemSocketFailure.StaleRequest));
    }

    /// <summary>Closes the outcome the modal is showing and returns to the backpack; nothing else changes.</summary>
    public void DismissResult()
    {
        if (_disposed || !_hasResult || IsPending) return;
        ClearOutcome();
        Message = null;
        Changed?.Invoke();
    }

    /// <summary>Cancelling changes nothing and sends nothing.</summary>
    public void Cancel()
    {
        if (_disposed || !IsConfirming) return;
        Close(null);
    }

    /// <summary>Sends the previewed request once. State Authority decides; nothing is installed here.</summary>
    public void Confirm()
    {
        if (_disposed || !IsConfirming || IsPending) return;
        if (_receiver.LastDamageTickPlusOne != _damageTickAtOpen)
        {
            Close(DamageCancelledMessage);
            return;
        }

        IsConfirming = false;
        Confirmation = null;
        if (_receiver.TryRequestSocketGem(_request))
        {
            _isPending = true;
            Message = PendingMessage;
        }
        else
        {
            Message = RequestNotSentMessage;
            ShowResult(UpgradeFeedbackKind.Error, Message);
        }
        Changed?.Invoke();
        if (!_isPending) Rejected?.Invoke(Message);
    }

    public const string DamageCancelledMessage = "El daño canceló el engarce. No se instaló nada; vuelve a intentarlo fuera de combate.";
    public const string RequestNotSentMessage = "No se pudo enviar el engarce. Comprueba tu conexión y vuelve a intentarlo.";

    /// <summary>Spanish feedback of a rejection with no piece context (a result that comes back from State Authority).</summary>
    public static string FailureMessage(RaidGemSocketFailure failure) => FailureMessage(failure, default);

    /// <summary>
    /// Spanish feedback of a rejection, in the style of <see cref="TownGemInstallSession.FailureMessage(string, bool, GemInstallFailureContext)"/>.
    /// </summary>
    public static string FailureMessage(RaidGemSocketFailure failure, GemInstallFailureContext context) => failure switch
    {
        RaidGemSocketFailure.None => "Gema engarzada.",
        RaidGemSocketFailure.Moving => "No puedes engarzar en movimiento. Quédate quieto y vuelve a intentarlo.",
        RaidGemSocketFailure.InCombat =>
            $"No puedes engarzar en combate. Espera {RaidGemSocketRules.OutOfCombatSeconds} s sin recibir daño ni atacar.",
        RaidGemSocketFailure.Unavailable => "No puedes engarzar ahora: estás abatido, aturdido, ocupado con otra acción o extrayendo.",
        RaidGemSocketFailure.InterruptedByDamage => DamageCancelledMessage,
        RaidGemSocketFailure.Incompatible => context.Category.HasValue
            ? GemSocketGuidance.Incompatible(context.Category.Value) : "Esta gema no es compatible con esta pieza",
        RaidGemSocketFailure.NoFreeSocket => !context.HasPiece ? "Esta pieza ya no tiene ranuras libres. Revisa sus ranuras y vuelve a intentarlo."
            : context.UnlockedSockets == 0 ? GemSocketGuidance.NoUnlockedSockets(context.Kind)
            : GemSocketGuidance.AllSocketsOccupied(context.Kind, context.UnlockedSockets),
        RaidGemSocketFailure.NotAGem => "Esta gema no se puede engarzar",
        RaidGemSocketFailure.InvalidTarget => "Esta pieza no admite gemas",
        RaidGemSocketFailure.StaleRequest or RaidGemSocketFailure.InvalidRequest => "El inventario cambió. Prepara el engarce de nuevo.",
        _ => "No se pudo engarzar la gema. Vuelve a intentarlo; si se repite, cierra y abre la mochila."
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _receiver.GemSocketResolved -= OnResolved;
        Changed = null;
        Rejected = null;
        Socketed = null;
    }

    private void OnResolved(RaidGemSocketFailure failure)
    {
        _isPending = false;
        Message = FailureMessage(failure);
        ShowResult(failure == RaidGemSocketFailure.None ? UpgradeFeedbackKind.Success : UpgradeFeedbackKind.Error, Message);
        if (_disposed) return;
        Changed?.Invoke();
        if (failure != RaidGemSocketFailure.None) Rejected?.Invoke(Message);
        else if (_catalog.TryGetByIndex(_request.GemCatalogIndex, out LootDefinition gem) && gem.GemDefinition != null)
            Socketed?.Invoke(_request.TargetSlot, gem.GemDefinition.Type);
    }

    /// <summary>The piece and gem facts a rejection explains itself with, read from the previewed pair.</summary>
    private GemInstallFailureContext ContextFor(LootDefinition gem, LootDefinition target, in EquipmentUnitNetworkData record)
    {
        if (!GemSocketRules.TryGetPieceKind(target.Category, out GemSocketPieceKind kind)) return default;
        GemSocketCompatibilityRules.TryGetEffectCategory(gem.GemDefinition.Type, out GemEffectCategory category);
        GemInstallSocketCounter.TryCount(record, target, _catalog, out _, out int unlocked);
        return new GemInstallFailureContext(kind, unlocked, category);
    }

    private bool Reject(RaidGemSocketFailure failure) => Reject(FailureMessage(failure));

    private bool Reject(string message)
    {
        Message = message;
        Changed?.Invoke();
        Rejected?.Invoke(message);
        return true;
    }

    /// <summary>A silent close (cancel) leaves nothing on screen; one with a reason (damage, stale preview) shows it as an error.</summary>
    private void Close(string message)
    {
        IsConfirming = false;
        Confirmation = null;
        Message = message;
        if (message != null) ShowResult(UpgradeFeedbackKind.Error, message);
        else ClearOutcome();
        Changed?.Invoke();
        if (message != null) Rejected?.Invoke(message);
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

    /// <summary>The blocks of the modal, with the sockets before and after read from the rules' own planned record.</summary>
    private GemInstallPreview BuildPreview(LootDefinition gem, LootDefinition target, in EquipmentUnitNetworkData before,
        in EquipmentUnitNetworkData after)
    {
        GemSocketCompatibilityRules.TryGetEffectCategory(gem.GemDefinition.Type, out GemEffectCategory category);
        int usedBefore = 0, usedAfter = 0, total = 0;
        GemInstallSocketCounter.TryCount(before, target, _catalog, out usedBefore, out total);
        GemInstallSocketCounter.TryCount(after, target, _catalog, out usedAfter, out total);
        return GemInstallPreview.Create(gem.DisplayName, category, target.DisplayName, usedBefore, usedAfter, total);
    }

    private bool StillPreviewed() =>
        _receiver.Revision == _request.ExpectedInventoryRevision &&
        TryRead(_request.GemSlot, out LootInventorySlot gem, out _, out _) && gem.CatalogIndex == _request.GemCatalogIndex &&
        TryRead(_request.TargetSlot, out LootInventorySlot target, out _, out EquipmentUnitNetworkData record) &&
        target.CatalogIndex == _request.TargetCatalogIndex && record.Equals(_request.TargetRecord);

    private bool TryRead(int slot, out LootInventorySlot inventory, out LootDefinition definition, out EquipmentUnitNetworkData record)
    {
        definition = null;
        record = default;
        return _receiver.TryGetInventorySlot(slot, out inventory) && inventory.IsValid &&
            _receiver.TryGetInventorySlotRecord(slot, out record) &&
            _catalog.TryGetByIndex(inventory.CatalogIndex, out definition) && definition != null;
    }
}
