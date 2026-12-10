using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Serialization;
using UnityEngine.UI;
using TMPro;

/// <summary>
/// Presentation of the Merchant Shop Prefab. It renders the <see cref="MerchantShopViewModel"/>
/// given by <see cref="TownMerchantPresenter"/> in three columns (Inventory grid, selected item,
/// merchant stock grid) above a footer that always shows the trade summary with Clear and Confirm.
/// The Inventory grid always shows every slot of its capacity, empty ones included; the merchant
/// grid shows only what is offered.
/// Flow: select a slot, choose a quantity, add or update its line, review the trade, then confirm
/// or clear it. Selection and quantity live in <see cref="MerchantShopInteraction"/>; this component
/// only binds widgets to it. It holds no services, network controller or economy rules.
/// </summary>
[DisallowMultipleComponent]
public sealed class MerchantShopUI : MonoBehaviour
{
    [Header("Header")]
    [SerializeField] private Button _closeButton;
    [SerializeField] private TMP_Text _titleText;
    [SerializeField] private TMP_Text _rotationCountdownText;

    [Header("Inventory and Merchant Stock Grids")]
    [SerializeField] private StoreItemUI _storeItemPrefab;
    [SerializeField] private Transform _playerInventoryContainer;
    [SerializeField] private Transform _merchantStockContainer;

    [Header("Center Panel - Details")]
    [SerializeField] private GameObject _centerPanelRoot; // Hidden while nothing is selected
    [SerializeField] private Image _detailIcon;
    [SerializeField] private TMP_Text _detailName;
    [SerializeField] private TMP_Text _detailType;
    [SerializeField] private TMP_Text _detailRarity;
    [SerializeField] private TMP_Text _detailDescription;
    [SerializeField] private TMP_Text _detailPropertiesText;

    [Header("Center Panel - Line")]
    [SerializeField] private Slider _quantitySlider;
    [SerializeField] private TMP_Text _quantityText;
    [SerializeField] private Button _decreaseQtyButton;
    [SerializeField] private Button _increaseQtyButton;
    [SerializeField] private TMP_Text _unitPriceText;
    [SerializeField] private TMP_Text _lineTotalText;
    [SerializeField] private TMP_Text _lineStateText;
    [SerializeField] private Button _actionButton;
    [SerializeField] private TMP_Text _actionButtonText;
    [SerializeField] private Button _removeLineButton;

    [Header("Footer - Trade Summary")]
    [FormerlySerializedAs("_topCurrencyText")]
    [SerializeField] private TMP_Text _currencyText;
    [SerializeField] private TMP_Text _purchaseTotalText;
    [SerializeField] private TMP_Text _saleTotalText;
    [SerializeField] private TMP_Text _balanceText;
    [SerializeField] private TMP_Text _capacityText;
    [SerializeField] private TMP_Text _feedbackText;
    [SerializeField] private Color _positiveBalanceColor = new Color(0.55f, 0.85f, 0.5f);
    [SerializeField] private Color _negativeBalanceColor = new Color(0.95f, 0.5f, 0.45f);
    [SerializeField] private Color _neutralBalanceColor = new Color(0.89f, 0.89f, 0.89f);

    [Header("Footer - Trade")]
    [SerializeField] private Button _clearButton;
    [SerializeField] private Button _confirmButton;

    [Header("Tabs - Blacksmith/Arcanist upgrades (TASK-303)")]
    [SerializeField] private GameObject _tabBar;
    [SerializeField] private Button _tradeTabButton;
    [SerializeField] private Button _upgradesTabButton;
    [Tooltip("Trade columns and footer, hidden while the Mejoras tab is shown.")]
    [SerializeField] private GameObject[] _tradeContent = new GameObject[0];
    [SerializeField] private MerchantUpgradePanel _upgradePanel;

    [Header("Tabs - Arcanist/Blacksmith gems (TASK-347)")]
    [SerializeField] private Button _gemsTabButton;
    [SerializeField] private MerchantGemPanel _gemPanel;

    [Header("Gem offers")]
    [Tooltip("Gem effect values shown in the detail of a gem offer; a missing or invalid asset logs one error and the effect line is left out.")]
    [SerializeField] private GemEffectConfig _gemEffectConfig;

    [Header("Rejection popup")]
    [Tooltip("Shown by the presenter after a confirmed rejection; the last child of the shell so it draws over every tab.")]
    [SerializeField] private MerchantRejectionPopupView _rejectionPopup;

    private bool _showingUpgrades;
    private bool _hasUpgrades;
    private bool _showingGems;
    private bool _hasGems;

    // The shop font has no arrow glyph.
    private const string Projection = " -> ";

    private readonly List<StoreItemUI> _merchantRows = new List<StoreItemUI>();
    private readonly List<StoreItemUI> _inventoryRows = new List<StoreItemUI>();
    private readonly GemEffectTableCache _gemEffects = new GemEffectTableCache();
    private MerchantShopInteraction _interaction;
    private MerchantShopViewModel _viewModel = MerchantShopViewModel.Unavailable;
    private string _resultMessage = string.Empty;

    [Header("Events")]
    [Tooltip("Fired to notify the player of a trade result (e.g. Success, RejectedByProfile).")]
    public UnityEvent<MerchantTransactionResult> OnTransactionResult;

    [Tooltip("Fired when the user clicks the close button.")]
    public UnityEvent OnCloseRequested;

    /// <summary>A confirmed trade result that is not a success; never raised by the draft checks that run before confirming.</summary>
    public event System.Action<MerchantRejectionNotice> RejectionConfirmed;

    private void Awake()
    {
        if (_closeButton != null) _closeButton.onClick.AddListener(RequestClose);
        if (_quantitySlider != null) _quantitySlider.onValueChanged.AddListener(OnSliderValueChanged);
        if (_decreaseQtyButton != null) _decreaseQtyButton.onClick.AddListener(OnDecreaseQuantityClicked);
        if (_increaseQtyButton != null) _increaseQtyButton.onClick.AddListener(OnIncreaseQuantityClicked);
        if (_actionButton != null) _actionButton.onClick.AddListener(OnApplyLineClicked);
        if (_removeLineButton != null) _removeLineButton.onClick.AddListener(OnRemoveLineClicked);
        if (_confirmButton != null) _confirmButton.onClick.AddListener(OnConfirmClicked);
        if (_clearButton != null) _clearButton.onClick.AddListener(OnClearClicked);
        if (_tradeTabButton != null) _tradeTabButton.onClick.AddListener(ShowTradeTab);
        if (_upgradesTabButton != null) _upgradesTabButton.onClick.AddListener(ShowUpgradesTab);
        if (_gemsTabButton != null) _gemsTabButton.onClick.AddListener(ShowGemsTab);

        Render();
        RenderTabs();
    }

    private void OnDestroy()
    {
        if (_closeButton != null) _closeButton.onClick.RemoveListener(RequestClose);
        if (_quantitySlider != null) _quantitySlider.onValueChanged.RemoveListener(OnSliderValueChanged);
        if (_decreaseQtyButton != null) _decreaseQtyButton.onClick.RemoveListener(OnDecreaseQuantityClicked);
        if (_increaseQtyButton != null) _increaseQtyButton.onClick.RemoveListener(OnIncreaseQuantityClicked);
        if (_actionButton != null) _actionButton.onClick.RemoveListener(OnApplyLineClicked);
        if (_removeLineButton != null) _removeLineButton.onClick.RemoveListener(OnRemoveLineClicked);
        if (_confirmButton != null) _confirmButton.onClick.RemoveListener(OnConfirmClicked);
        if (_clearButton != null) _clearButton.onClick.RemoveListener(OnClearClicked);
        if (_tradeTabButton != null) _tradeTabButton.onClick.RemoveListener(ShowTradeTab);
        if (_upgradesTabButton != null) _upgradesTabButton.onClick.RemoveListener(ShowUpgradesTab);
        if (_gemsTabButton != null) _gemsTabButton.onClick.RemoveListener(ShowGemsTab);
    }

    /// <summary>
    /// Connects the Mejoras tab for the Blacksmith or Arcanist; null hides the tabs (General Merchant).
    /// The trade tab is always shown first when a merchant opens.
    /// </summary>
    public void BindUpgrades(IMerchantUpgradeIntentions intentions)
    {
        _hasUpgrades = intentions != null && _upgradePanel != null;
        _showingUpgrades = false;
        _showingGems = false;
        if (_upgradePanel != null) _upgradePanel.Bind(_hasUpgrades ? intentions : null);
        RenderTabs();
    }

    /// <summary>
    /// Connects the Gemas tab for the Arcanist (fusion, extraction) or the Blacksmith (gem removal); null hides it for every
    /// other merchant. The trade tab is always shown first when a merchant opens.
    /// </summary>
    public void BindGems(IMerchantGemIntentions intentions)
    {
        _hasGems = intentions != null && _gemPanel != null;
        _showingUpgrades = false;
        _showingGems = false;
        if (_gemPanel != null) _gemPanel.Bind(_hasGems ? intentions : null);
        RenderTabs();
    }

    /// <summary>The popup that tells the player a confirmed operation was rejected.</summary>
    public MerchantRejectionPopupView RejectionPopup => _rejectionPopup;

    public bool IsShowingUpgrades => _showingUpgrades;
    public bool IsShowingGems => _showingGems;
    public bool HasGemsTab => _hasGems;

    public void ShowTradeTab()
    {
        _showingUpgrades = false;
        _showingGems = false;
        RenderTabs();
        Render();
    }

    public void ShowUpgradesTab()
    {
        if (!_hasUpgrades) return;
        _showingUpgrades = true;
        _showingGems = false;
        RenderTabs();
    }

    public void ShowGemsTab()
    {
        if (!_hasGems) return;
        _showingGems = true;
        _showingUpgrades = false;
        RenderTabs();
    }

    private void RenderTabs()
    {
        bool trade = !_showingUpgrades && !_showingGems;
        if (_tabBar != null) _tabBar.SetActive(_hasUpgrades || _hasGems);
        foreach (GameObject content in _tradeContent) if (content != null) content.SetActive(trade);
        if (_upgradePanel != null) _upgradePanel.gameObject.SetActive(_showingUpgrades);
        if (_gemPanel != null) _gemPanel.gameObject.SetActive(_showingGems);
        if (_tradeTabButton != null) _tradeTabButton.interactable = !trade;
        if (_upgradesTabButton != null) _upgradesTabButton.interactable = !_showingUpgrades;
        if (_gemsTabButton != null)
        {
            _gemsTabButton.gameObject.SetActive(_hasGems);
            _gemsTabButton.interactable = !_showingGems;
        }
    }

    /// <summary>
    /// Connects the trade intentions of the session being shown. A session presents its first
    /// view model while it is created, before binding, so the latest one is applied here.
    /// </summary>
    public void Bind(IMerchantShopIntentions intentions)
    {
        _interaction = intentions != null ? new MerchantShopInteraction(intentions) : null;
        _resultMessage = string.Empty;
        _interaction?.Present(_viewModel);
        Render();
    }

    public void Unbind()
    {
        if (_rejectionPopup != null) _rejectionPopup.Hide();
        BindUpgrades(null);
        BindGems(null);
        _interaction = null;
        _viewModel = MerchantShopViewModel.Unavailable;
        _resultMessage = string.Empty;
        ClearRows(_merchantRows);
        ClearRows(_inventoryRows);
        Render();
    }

    public void Present(MerchantShopViewModel viewModel)
    {
        _viewModel = viewModel ?? MerchantShopViewModel.Unavailable;
        if (_interaction == null)
        {
            return;
        }

        _interaction.Present(_viewModel);
        Render();
    }

    public void PresentResult(MerchantTransactionResult result)
    {
        _resultMessage = MerchantTradeFeedback.DescribeResult(result, _interaction?.ViewModel);
        RenderSummary();
        bool succeeded = result == MerchantTransactionResult.Success ||
            result == MerchantTransactionResult.AlreadyApplied;
        if (_feedbackText != null)
        {
            UiFeedbackPulse.Play(_feedbackText.gameObject, succeeded ? UiPulseKind.Success : UiPulseKind.Rejection);
        }

        OnTransactionResult?.Invoke(result);
        if (!succeeded)
        {
            RejectionConfirmed?.Invoke(MerchantRejectionNotice.ForShop(_resultMessage));
        }
    }

    private void Render()
    {
        if (_interaction != null)
        {
            MerchantShopViewModel viewModel = _interaction.ViewModel;
            PresentRows(_merchantStockContainer, _merchantRows, viewModel.MerchantRows, slotCount: 0);
            PresentRows(_playerInventoryContainer, _inventoryRows, viewModel.InventoryRows, viewModel.SlotCapacity);
        }

        RenderSummary();
        RenderSelection();
    }

    /// <summary>
    /// Presents the rows in order, then empty slots up to <paramref name="slotCount"/>. Slot
    /// instances are reused; each one is fully re-rendered, so its identity follows its row.
    /// </summary>
    private void PresentRows(Transform container, List<StoreItemUI> instances, IReadOnlyList<MerchantShopRowViewModel> rows, int slotCount)
    {
        if (container == null || _storeItemPrefab == null)
        {
            return;
        }

        int count = Mathf.Max(rows.Count, slotCount);
        instances.RemoveAll(instance => instance == null);
        while (instances.Count > count)
        {
            int last = instances.Count - 1;
            Destroy(instances[last].gameObject);
            instances.RemoveAt(last);
        }

        while (instances.Count < count)
        {
            instances.Add(Instantiate(_storeItemPrefab, container));
        }

        for (int i = 0; i < count; i++)
        {
            if (i < rows.Count)
            {
                MerchantShopRowViewModel row = rows[i];
                instances[i].Present(row, _interaction.IsSelected(row),
                    (lootId, isMerchantStock) => OnRowSelected(lootId, isMerchantStock, row.BuybackEntryId));
            }
            else
            {
                instances[i].PresentEmpty();
            }
        }
    }

    private static void ClearRows(List<StoreItemUI> instances)
    {
        foreach (StoreItemUI instance in instances)
        {
            if (instance != null)
            {
                Destroy(instance.gameObject);
            }
        }

        instances.Clear();
    }

    private void RenderSummary()
    {
        MerchantShopViewModel viewModel = _interaction?.ViewModel ?? MerchantShopViewModel.Unavailable;

        string title = viewModel.Title;
        if (!string.IsNullOrEmpty(viewModel.RotationCountdown))
        {
            if (_rotationCountdownText != null)
            {
                SetText(_rotationCountdownText, $"Rotación en: {viewModel.RotationCountdown}");
            }
            else
            {
                title = $"{title}  •  Rotación en: {viewModel.RotationCountdown}";
            }
        }
        else if (_rotationCountdownText != null)
        {
            SetText(_rotationCountdownText, string.Empty);
        }

        SetText(_titleText, title);

        SetText(_currencyText, viewModel.ConfirmedCurrency + Projection + viewModel.ProjectedCurrency);
        SetText(_purchaseTotalText, $"Compra: {viewModel.PurchaseTotal} Oro");
        SetText(_saleTotalText, $"Venta: {viewModel.SaleTotal} Oro");
        RenderBalance(viewModel.Balance);
        SetText(_capacityText,
            $"Espacio: {viewModel.OccupiedSlots}/{viewModel.SlotCapacity}{Projection}{viewModel.ProjectedOccupiedSlots}/{viewModel.SlotCapacity}");

        // A trade outcome stays visible until the next edit; an in-flight request always wins.
        SetText(_feedbackText, !viewModel.IsInFlight && !string.IsNullOrEmpty(_resultMessage)
            ? _resultMessage
            : FeedbackWithNotice(viewModel));

        if (_confirmButton != null) _confirmButton.interactable = _interaction != null && _interaction.CanConfirm;
        if (_clearButton != null) _clearButton.interactable = _interaction != null && _interaction.CanClear;
    }

    // The shop notice (for example the gem offers could not be loaded) shows while the draft is empty; a draft's own block wins.
    private static string FeedbackWithNotice(MerchantShopViewModel viewModel) =>
        !viewModel.HasDraft && !string.IsNullOrEmpty(viewModel.Notice)
            ? viewModel.Notice
            : MerchantTradeFeedback.DescribePrimaryBlock(viewModel);

    // The sign and the wording, not only the color, tell whether the trade pays or costs Gold.
    private void RenderBalance(long balance)
    {
        string meaning = balance > 0 ? "a favor" : balance < 0 ? "a pagar" : "sin cambio";
        SetText(_balanceText, $"Balance: {balance.ToString("+#;-#;0")} Oro {meaning}");
        if (_balanceText != null)
        {
            _balanceText.color = balance > 0 ? _positiveBalanceColor : balance < 0 ? _negativeBalanceColor : _neutralBalanceColor;
        }
    }

    private void RenderSelection()
    {
        if (_showingUpgrades || _showingGems) return;
        if (_interaction == null || !_interaction.HasSelection)
        {
            if (_centerPanelRoot != null) _centerPanelRoot.SetActive(false);
            return;
        }

        if (_centerPanelRoot != null) _centerPanelRoot.SetActive(true);

        MerchantShopRowViewModel row = _interaction.SelectedRow;
        LootDefinition definition = row.Definition;
        // A gem offer shows its category, effect and cap (Doc 25 sections 8 and 9); every other item keeps its definition-only text.
        EquipmentTooltipPresentation information = definition != null && definition.GemDefinition != null
            ? EquipmentTooltipPresentationBuilder.Build(definition, default(GemInstance), _gemEffects.ResolveFor(definition, null, _gemEffectConfig, this))
            : EquipmentTooltipPresentationBuilder.Build(definition);

        if (_detailIcon != null) _detailIcon.sprite = definition != null ? definition.Icon : null;
        string titleSuffix = row.IsBuyback ? " (Recompra)" : (row.IsDemand ? " [Demanda +20%]" : row.IsWeekly ? " [Semanal]" : string.Empty);
        SetText(_detailName, (information.CanShow ? information.Title : row.LootId.Value) + titleSuffix);
        // The tooltip's Spanish type line ("Gema convencional · Fragmento", "Consumible"), never the enum name.
        SetText(_detailType, information.Details != null ? information.Details.Subtitle : string.Empty);
        SetText(_detailRarity, definition != null ? "Rareza: " + RarityLabel(definition.Rarity) : string.Empty);
        SetText(_detailDescription, DescribeDetail(definition, row));
        SetText(_detailPropertiesText, information.Body);

        if (_quantitySlider != null)
        {
            _quantitySlider.minValue = 1;
            _quantitySlider.maxValue = _interaction.MaxQuantity;
            _quantitySlider.SetValueWithoutNotify(_interaction.Quantity);
            _quantitySlider.interactable = _interaction.CanChangeQuantity;
        }

        SetText(_quantityText, _interaction.Quantity.ToString());
        if (_decreaseQtyButton != null) _decreaseQtyButton.interactable = _interaction.CanDecreaseQuantity;
        if (_increaseQtyButton != null) _increaseQtyButton.interactable = _interaction.CanIncreaseQuantity;

        string unitPriceText = row.IsDemand ? $"{row.UnitPrice} Oro (+20% Demanda)" : $"{row.UnitPrice} Oro";
        SetText(_unitPriceText, unitPriceText);
        SetText(_lineTotalText, $"{_interaction.LineTotal} Oro");
        SetText(_lineStateText, DescribeLine(row));
        SetText(_actionButtonText, _interaction.LineAction == MerchantShopLineAction.Update ? "Actualizar" : "Agregar");
        if (_actionButton != null) _actionButton.interactable = _interaction.CanApplyLine;
        if (_removeLineButton != null) _removeLineButton.interactable = _interaction.CanRemoveLine;
    }

    // The catalog description, then the weekly stock explanation of a weekly gem offer (what is left and when it resets).
    private string DescribeDetail(LootDefinition definition, MerchantShopRowViewModel row)
    {
        string description = definition != null ? definition.Description : string.Empty;
        string explanation = row.IsBuyback
            ? MerchantTradeFeedback.DescribeBuybackRule(row)
            : MerchantTradeFeedback.DescribeWeeklyStock(row, _interaction?.ViewModel?.RotationCountdown);
        if (explanation.Length == 0) return description;
        return string.IsNullOrEmpty(description) ? explanation : description + "\n" + explanation;
    }

    private static string RarityLabel(LootRarity rarity) => rarity switch
    {
        LootRarity.Common => "Común",
        LootRarity.Uncommon => "Poco común",
        LootRarity.Rare => "Rara",
        LootRarity.Epic => "Épica",
        LootRarity.Legendary => "Legendaria",
        _ => rarity.ToString()
    };

    private static string DescribeLine(MerchantShopRowViewModel row)
    {
        if (row.DraftAmount <= 0)
        {
            return row.IsExhausted ? "Agotado" : "Sin agregar";
        }

        return $"{(row.IsBuyback ? "Recompra" : row.IsMerchantStock ? "Compra" : "Venta")} agregada: {row.DraftAmount}";
    }

    private static void SetText(TMP_Text text, string value)
    {
        if (text != null)
        {
            text.text = value;
        }
    }

    private void RequestClose()
    {
        OnCloseRequested?.Invoke();
    }

    private void OnItemSelected(LootId lootId, bool isMerchantStock) => OnRowSelected(lootId, isMerchantStock, null);

    private void OnRowSelected(LootId lootId, bool isMerchantStock, string buybackEntryId)
    {
        if (_interaction != null && _interaction.Select(lootId, isMerchantStock, buybackEntryId))
        {
            Render();
        }
    }

    private void OnSliderValueChanged(float value)
    {
        if (_interaction != null && _interaction.SetQuantity(Mathf.RoundToInt(value)))
        {
            RenderSelection();
        }
    }

    private void OnDecreaseQuantityClicked()
    {
        if (_interaction != null && _interaction.DecreaseQuantity())
        {
            RenderSelection();
        }
    }

    private void OnIncreaseQuantityClicked()
    {
        if (_interaction != null && _interaction.IncreaseQuantity())
        {
            RenderSelection();
        }
    }

    // Edits re-render through Present, which the session calls synchronously on every change.

    private void OnApplyLineClicked()
    {
        _resultMessage = string.Empty;
        _interaction?.ApplyLine();
    }

    private void OnRemoveLineClicked()
    {
        _resultMessage = string.Empty;
        _interaction?.RemoveLine();
    }

    private void OnClearClicked()
    {
        _resultMessage = string.Empty;
        _interaction?.Clear();
    }

    private void OnConfirmClicked()
    {
        if (_interaction == null)
        {
            return;
        }

        _resultMessage = string.Empty;
        _interaction.Confirm();
        RenderSummary();
    }
}
