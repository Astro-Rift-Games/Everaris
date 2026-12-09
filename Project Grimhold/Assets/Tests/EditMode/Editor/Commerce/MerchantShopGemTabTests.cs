#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

/// <summary>
/// TASK-347 T3 (S8): the Gemas tab exists only for the Arcanist (fusion, extraction) and the Blacksmith (gem removal, and since
/// TASK-348 imbuing) and is hidden for every other merchant; showing it swaps the trade columns and the Mejoras panel for the gem panel.
/// </summary>
public sealed class MerchantShopGemTabTests
{
    private const string PrefabPath = "Assets/Prefabs/UI/MerchantShopUI.prefab";
    private MerchantShopUI _ui;

    [SetUp]
    public void SetUp()
    {
        var prefab = AssetDatabase.LoadAssetAtPath<MerchantShopUI>(PrefabPath);
        Assert.That(prefab, Is.Not.Null, PrefabPath);
        _ui = Object.Instantiate(prefab);
    }

    [TearDown]
    public void TearDown() => Object.DestroyImmediate(_ui.gameObject);

    [Test]
    public void Policy_ArcanistFusesAndExtracts_BlacksmithRemovesAndImbues_OthersHaveNoTab()
    {
        Assert.That(MerchantGemTabPolicy.OperationsFor(TownMerchantType.Arcanist),
            Is.EqualTo(new[] { MerchantGemOperation.Fusion, MerchantGemOperation.Extraction }));
        Assert.That(MerchantGemTabPolicy.OperationsFor(TownMerchantType.Blacksmith),
            Is.EqualTo(new[] { MerchantGemOperation.Removal, MerchantGemOperation.Imbuing }), "TASK-348: the Blacksmith now also imbues");
        Assert.That(MerchantGemTabPolicy.OperationsFor(TownMerchantType.General), Is.Empty);
        Assert.That(MerchantGemTabPolicy.HasTab(TownMerchantType.Arcanist), Is.True);
        Assert.That(MerchantGemTabPolicy.HasTab(TownMerchantType.Blacksmith), Is.True);
        Assert.That(MerchantGemTabPolicy.HasTab(TownMerchantType.General), Is.False);
        Assert.That(Enum.GetValues(typeof(TownMerchantType)).Cast<TownMerchantType>()
            .Where(MerchantGemTabPolicy.HasTab), Is.EquivalentTo(new[] { TownMerchantType.Arcanist, TownMerchantType.Blacksmith }),
            "any merchant added later must opt in explicitly");
    }

    [Test]
    public void Policy_LabelsTheFourOperationsInSpanish()
    {
        Assert.That(MerchantGemTabPolicy.Label(MerchantGemOperation.Fusion), Is.EqualTo("Fusión"));
        Assert.That(MerchantGemTabPolicy.Label(MerchantGemOperation.Extraction), Is.EqualTo("Extracción"));
        Assert.That(MerchantGemTabPolicy.Label(MerchantGemOperation.Removal), Is.EqualTo("Destruir gemas"));
        Assert.That(MerchantGemTabPolicy.Label(MerchantGemOperation.Imbuing), Is.EqualTo("Imbuir"));
    }

    [Test]
    public void BindingTheGemPanel_ForTheBlacksmith_ShowsBothOperationButtons()
    {
        var intentions = new StubGemIntentions();
        _ui.BindGems(intentions);
        var panel = Field<MerchantGemPanel>(_ui, "_gemPanel");

        intentions.Raise(new MerchantGemViewModel(Array.Empty<MerchantUpgradeRowViewModel>(),
            new[]
            {
                new MerchantGemViewModel.Mode(MerchantGemOperation.Removal, "Destruir gemas", false),
                new MerchantGemViewModel.Mode(MerchantGemOperation.Imbuing, "Imbuir", true)
            }, MerchantGemOperation.Imbuing, "Imbución elemental", "Espada + Esquirla de Fuego", new[] { "Resultado: Fuego II" },
            Array.Empty<UpgradeCostLine>(), string.Empty, string.Empty, UpgradeFeedbackKind.None,
            MerchantGemViewModel.PrimaryAction.Begin, "Imbuir", true, true, false, false, false));

        var buttons = Field<Button[]>(panel, "_operationButtons");
        var labels = Field<TMPro.TMP_Text[]>(panel, "_operationLabels");
        Assert.That(buttons[0].gameObject.activeSelf, Is.True);
        Assert.That(buttons[1].gameObject.activeSelf, Is.True, "the Blacksmith's second mode fits the existing second button; the prefab is unchanged");
        Assert.That(labels[0].text, Is.EqualTo("Destruir gemas"));
        Assert.That(labels[1].text, Is.EqualTo("Imbuir"));
        Assert.That(Field<TMPro.TMP_Text>(panel, "_confirmLabel").text, Is.EqualTo("Imbuir"));
        Assert.That(Field<TMPro.TMP_Text>(panel, "_previewText").text, Is.EqualTo("Resultado: Fuego II"));
    }

    [Test]
    public void WithoutGemIntentions_TheTabIsHidden_AndShowGemsTabIsIgnored()
    {
        _ui.BindGems(null);

        Assert.That(_ui.HasGemsTab, Is.False);
        Assert.That(GemsTabButton().gameObject.activeSelf, Is.False);
        Assert.That(TabBar().activeSelf, Is.False, "a General Merchant shows no tab bar at all");
        _ui.ShowGemsTab();
        Assert.That(_ui.IsShowingGems, Is.False);
        Assert.That(GemPanel().activeSelf, Is.False);
    }

    [Test]
    public void WithGemIntentions_TheTabAppearsNextToTheMejoras_ButTheTradeTabOpensFirst()
    {
        _ui.BindUpgrades(new StubUpgradeIntentions());
        _ui.BindGems(new StubGemIntentions());

        Assert.That(_ui.HasGemsTab, Is.True);
        Assert.That(TabBar().activeSelf, Is.True);
        Assert.That(GemsTabButton().gameObject.activeSelf, Is.True);
        Assert.That(_ui.IsShowingGems, Is.False);
        Assert.That(_ui.IsShowingUpgrades, Is.False);
        Assert.That(GemPanel().activeSelf, Is.False);
        Assert.That(TradeContent().All(c => c.activeSelf), Is.True, "the trade columns are what opens first");
    }

    [Test]
    public void GemsTab_SwapsTheTradeColumnsAndTheMejorasPanelForTheGemPanel_AndBack()
    {
        var upgrades = UpgradePanel();
        _ui.BindUpgrades(new StubUpgradeIntentions());
        _ui.BindGems(new StubGemIntentions());

        _ui.ShowGemsTab();

        Assert.That(_ui.IsShowingGems, Is.True);
        Assert.That(GemPanel().activeSelf, Is.True);
        Assert.That(upgrades.activeSelf, Is.False);
        Assert.That(TradeContent().All(c => !c.activeSelf), Is.True);
        Assert.That(GemsTabButton().interactable, Is.False, "the shown tab is the disabled one");
        Assert.That(TradeTabButton().interactable, Is.True);
        Assert.That(UpgradesTabButton().interactable, Is.True);

        _ui.ShowUpgradesTab();
        Assert.That(_ui.IsShowingGems, Is.False);
        Assert.That(GemPanel().activeSelf, Is.False);
        Assert.That(upgrades.activeSelf, Is.True);
        Assert.That(GemsTabButton().interactable, Is.True);

        _ui.ShowGemsTab();
        _ui.ShowTradeTab();
        Assert.That(_ui.IsShowingGems || _ui.IsShowingUpgrades, Is.False);
        Assert.That(GemPanel().activeSelf, Is.False);
        Assert.That(TradeContent().All(c => c.activeSelf), Is.True);
        Assert.That(TradeTabButton().interactable, Is.False);
    }

    [Test]
    public void Unbind_HidesTheGemTab_SoTheNextMerchantStartsClean()
    {
        _ui.BindUpgrades(new StubUpgradeIntentions());
        _ui.BindGems(new StubGemIntentions());
        _ui.ShowGemsTab();

        _ui.Unbind();

        Assert.That(_ui.HasGemsTab, Is.False);
        Assert.That(_ui.IsShowingGems, Is.False);
        Assert.That(GemPanel().activeSelf, Is.False);
        Assert.That(TabBar().activeSelf, Is.False);
    }

    [Test]
    public void ReBindingForAnotherMerchant_DropsTheShownGemTab()
    {
        _ui.BindUpgrades(new StubUpgradeIntentions());
        _ui.BindGems(new StubGemIntentions());
        _ui.ShowGemsTab();

        _ui.BindUpgrades(new StubUpgradeIntentions());
        _ui.BindGems(null);

        Assert.That(_ui.IsShowingGems, Is.False);
        Assert.That(_ui.HasGemsTab, Is.False);
        Assert.That(TabBar().activeSelf, Is.True, "the Mejoras tab stays for a merchant with upgrades only");
        Assert.That(GemsTabButton().gameObject.activeSelf, Is.False);
    }

    [Test]
    public void BindingTheGemPanel_RendersTheViewModelOfTheIntentions()
    {
        var intentions = new StubGemIntentions();
        _ui.BindGems(intentions);
        var panel = Field<MerchantGemPanel>(_ui, "_gemPanel");

        intentions.Raise(new MerchantGemViewModel(Array.Empty<MerchantUpgradeRowViewModel>(),
            new[] { new MerchantGemViewModel.Mode(MerchantGemOperation.Removal, "Destruir gemas", true) }, MerchantGemOperation.Removal,
            "Destruir gemas", "Estoque", new[] { "Se destruirán 2 gemas instaladas; el equipo se conserva" },
            Array.Empty<UpgradeCostLine>(), string.Empty, string.Empty, UpgradeFeedbackKind.None,
            MerchantGemViewModel.PrimaryAction.Begin, "Destruir gemas", true, true, false, false, false));

        Assert.That(Field<TMPro.TMP_Text>(panel, "_selectedTitleText").text, Is.EqualTo("Destruir gemas"));
        Assert.That(Field<TMPro.TMP_Text>(panel, "_previewText").text, Is.EqualTo("Se destruirán 2 gemas instaladas; el equipo se conserva"));
        Assert.That(Field<Button>(panel, "_confirmButton").interactable, Is.True);
        Assert.That(Field<TMPro.TMP_Text>(panel, "_confirmLabel").text, Is.EqualTo("Destruir gemas"));
        var buttons = Field<Button[]>(panel, "_operationButtons");
        Assert.That(buttons[0].gameObject.activeSelf, Is.True);
        Assert.That(buttons[1].gameObject.activeSelf, Is.False, "a single-operation merchant shows a single mode");
    }

    private T Field<T>(object owner, string name) where T : class =>
        owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(owner) as T;

    private GameObject TabBar() => Field<GameObject>(_ui, "_tabBar");
    private GameObject GemPanel() => Field<MerchantGemPanel>(_ui, "_gemPanel").gameObject;
    private GameObject UpgradePanel() => Field<MerchantUpgradePanel>(_ui, "_upgradePanel").gameObject;
    private Button GemsTabButton() => Field<Button>(_ui, "_gemsTabButton");
    private Button TradeTabButton() => Field<Button>(_ui, "_tradeTabButton");
    private Button UpgradesTabButton() => Field<Button>(_ui, "_upgradesTabButton");
    private GameObject[] TradeContent() => Field<GameObject[]>(_ui, "_tradeContent");

    private sealed class StubGemIntentions : IMerchantGemIntentions
    {
        public MerchantGemViewModel Current { get; private set; } = MerchantGemViewModel.Empty;
        public event Action<MerchantGemViewModel> Changed;
        public void Raise(MerchantGemViewModel model) { Current = model; Changed?.Invoke(model); }
        public void SelectMode(MerchantGemOperation operation) { }
        public void SelectItem(int index) { }
        public Task PrimaryAsync() => Task.CompletedTask;
        public void Cancel() { }
    }

    private sealed class StubUpgradeIntentions : IMerchantUpgradeIntentions
    {
        public MerchantUpgradeViewModel Current => MerchantUpgradeViewModel.Empty;
        public event Action<MerchantUpgradeViewModel> Changed { add { } remove { } }
        public void SelectTarget(int index) { }
        public void SelectOperation(NpcUpgradeOperation operation) { }
        public Task ConfirmAsync() => Task.CompletedTask;
        public void Cancel() { }
    }
}
#endif
