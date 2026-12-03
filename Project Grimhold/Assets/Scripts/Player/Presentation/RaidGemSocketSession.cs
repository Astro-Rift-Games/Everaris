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

    public event Action Changed;

    /// <summary>The preview and confirm window is open.</summary>
    public bool IsConfirming { get; private set; }

    /// <summary>A confirmed request is waiting for State Authority's answer.</summary>
    public bool IsPending => _isPending || _receiver != null && _receiver.HasSocketRequestInFlight;

    public bool LocksMutations => IsConfirming || IsPending;
    public string Confirmation { get; private set; }
    public string Message { get; private set; }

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
            !gem.IsSocketableGem || gem.LootId != draggedGem || gemSlot == targetSlot ||
            !TryRead(targetSlot, out LootInventorySlot targetInventory, out LootDefinition target, out EquipmentUnitNetworkData record) ||
            !GemSocketRules.TryGetPieceKind(target.Category, out _)) return false;
        if (LocksMutations) return true;

        RaidGemSocketFailure plan = RaidGemSocketRules.TryPlan(gem, target, record, _catalog, out _);
        if (plan != RaidGemSocketFailure.None) return Reject(plan);
        _request = new RaidGemSocketRequest(gemSlot, targetSlot, gemInventory.CatalogIndex, targetInventory.CatalogIndex, record);
        _damageTickAtOpen = _receiver.LastDamageTickPlusOne;
        Confirmation = $"¿Engarzar {gem.DisplayName} en {target.DisplayName}? Es permanente.";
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
            Close("El daño canceló el engarce");
            return;
        }

        if (!StillPreviewed()) Close(FailureMessage(RaidGemSocketFailure.StaleRequest));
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
            Close("El daño canceló el engarce");
            return;
        }

        IsConfirming = false;
        Confirmation = null;
        if (_receiver.TryRequestSocketGem(_request))
        {
            _isPending = true;
            Message = "Engarzando gema…";
        }
        else Message = "No se pudo engarzar la gema";
        Changed?.Invoke();
    }

    /// <summary>Spanish feedback of a rejection, in the style of <see cref="TownGemInstallSession.FailureMessage"/>.</summary>
    public static string FailureMessage(RaidGemSocketFailure failure) => failure switch
    {
        RaidGemSocketFailure.None => "Gema engarzada",
        RaidGemSocketFailure.Moving => "No podés engarzar en movimiento",
        RaidGemSocketFailure.InCombat => "Esperá 5 s fuera de combate",
        RaidGemSocketFailure.Unavailable => "No podés engarzar ahora",
        RaidGemSocketFailure.InterruptedByDamage => "El daño canceló el engarce",
        RaidGemSocketFailure.Incompatible => "Esta gema no es compatible con esta pieza",
        RaidGemSocketFailure.NoFreeSocket => "Esta pieza no tiene ranuras libres",
        RaidGemSocketFailure.NotAGem => "Esta gema no se puede engarzar",
        RaidGemSocketFailure.InvalidTarget => "Esta pieza no admite gemas",
        RaidGemSocketFailure.StaleRequest or RaidGemSocketFailure.InvalidRequest => "El inventario cambió. Volvé a intentarlo",
        _ => "No se pudo engarzar la gema"
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _receiver.GemSocketResolved -= OnResolved;
        Changed = null;
    }

    private void OnResolved(RaidGemSocketFailure failure)
    {
        _isPending = false;
        Message = FailureMessage(failure);
        if (!_disposed) Changed?.Invoke();
    }

    private bool Reject(RaidGemSocketFailure failure)
    {
        Message = FailureMessage(failure);
        Changed?.Invoke();
        return true;
    }

    private void Close(string message)
    {
        IsConfirming = false;
        Confirmation = null;
        Message = message;
        Changed?.Invoke();
    }

    private bool StillPreviewed() =>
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
