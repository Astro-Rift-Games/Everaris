#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Explicit, idempotent Editor authoring of the Town Raid preparation panel's Waiting-state hierarchy: the member
/// card prefabs, the team box prefab and the large <c>PreparationPanel</c> of <c>TownRaidPreparationView.prefab</c>.
/// Everything is built on the Charcoal atlas and the shared text/button styles, and every serialized reference is
/// wired here, so the prefab is reproducible instead of hand-edited YAML. Texts come from the pure panel rules.
/// </summary>
public static class TownRaidPreparationPanelComposition
{
    public const string ViewPath = "Assets/Prefabs/TownRaidPreparationView.prefab";
    public const string CardPath = "Assets/Prefabs/UI/TownRaidPreparationMemberCard.prefab";
    public const string CompactCardPath = "Assets/Prefabs/UI/TownRaidPreparationCompactMemberCard.prefab";
    public const string TeamBoxPath = "Assets/Prefabs/UI/TownRaidPreparationTeamBox.prefab";
    // The structured tooltip the inventory and the stash author; this panel copies its configuration, never edits it.
    private const string TooltipSourcePath = "Assets/Prefabs/UI/StashInventory.prefab";
    private const string AtlasPath = "Assets/Art/UI/Charcoal/grimhold-ui-charcoal.png";
    private const string FontPath = "Assets/Art/Fonts/alagard/alagard SDF.asset";

    // Layout of the Waiting-state panel at the 1920x1080 reference resolution.
    private const float BigCardWidth = 296f;
    private const float BigCardHeight = 330f;
    private const float BigPortrait = 192f;
    private const float CompactCardWidth = 150f;
    private const float CompactCardHeight = 142f;
    private const float CompactPortrait = 64f;
    private const float TeamBoxWidth = 320f;
    private const float TeamBoxHeight = 192f;
    private const float NoPreparationWidth = 1060f;
    private const float NoPreparationHeight = 700f;
    private const float CodeCellWidth = 62f;
    private const float CodeCellHeight = 72f;
    private const float CodeCellSpacing = 10f;

    private static Dictionary<string, Sprite> _sprites;
    private static TMP_FontAsset _font;

    [MenuItem("Grimhold/Author Town Raid preparation panel")]
    public static void Apply()
    {
        _sprites = AssetDatabase.LoadAllAssetsAtPath(AtlasPath).OfType<Sprite>().ToDictionary(s => s.name);
        _font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(FontPath)
            ?? throw new InvalidOperationException(FontPath + " missing.");

        Edit(CardPath, root => ConfigureCard(root, compact: false));
        if (AssetDatabase.LoadAssetAtPath<GameObject>(CompactCardPath) == null)
        {
            if (!AssetDatabase.CopyAsset(CardPath, CompactCardPath))
                throw new InvalidOperationException("Could not create " + CompactCardPath);
        }

        Edit(CompactCardPath, root => ConfigureCard(root, compact: true));
        AuthorTeamBox();
        Edit(ViewPath, AuthorView);
        // SaveAsPrefabAsset persists only the targeted prefabs; never flush unrelated dirty assets.
        Debug.Log("TOWN_RAID_PREPARATION_PANEL_COMPOSITION_COMPLETE");
    }

    // ------------------------------------------------------------------------------------------------ cards

    private static void ConfigureCard(GameObject root, bool compact)
    {
        float width = compact ? CompactCardWidth : BigCardWidth;
        float height = compact ? CompactCardHeight : BigCardHeight;
        float portraitSize = compact ? CompactPortrait : BigPortrait;
        float pad = compact ? 4f : 8f;
        // The portrait layers were authored at 3x a 96px window; the same 32-native-pixel window at 2x / 6x stays crisp.
        float layerScale = portraitSize / 32f;

        var rect = (RectTransform)root.transform;
        rect.sizeDelta = new Vector2(width, height);
        var button = root.GetComponent<Button>();
        if (button != null) UnityEngine.Object.DestroyImmediate(button);
        Image background = root.GetComponent<Image>();
        SetSprite(background, "inner_flat", Image.Type.Sliced);
        background.color = Color.white;
        background.raycastTarget = false;

        // Portrait window with its Charcoal frame.
        RectTransform portrait = (RectTransform)Deep(root.transform, "Portrait");
        SetRect(portrait, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
            new Vector2(0f, -pad), new Vector2(portraitSize, portraitSize));
        Image frame = GetOrAdd<Image>(portrait.gameObject);
        SetSprite(frame, "inner_thin_border", Image.Type.Sliced);
        frame.raycastTarget = false;
        foreach (Transform layer in portrait)
        {
            var layerRect = (RectTransform)layer;
            layerRect.sizeDelta = new Vector2(layerScale * 96f, layerScale * 96f);
            layerRect.anchoredPosition = new Vector2(0f, -2f * layerScale);
            layer.GetComponent<Image>().raycastTarget = false;
        }

        // Name, state dot and state.
        RectTransform name = (RectTransform)Deep(root.transform, "Name");
        RectTransform state = (RectTransform)Deep(root.transform, "State");
        RectTransform dot = (RectTransform)Deep(root.transform, "StateDot") ?? NewDot(root.transform);
        RectTransform nameRow = (RectTransform)Deep(root.transform, compact ? "NameRow" : "StateRow") ?? NewRow(root.transform, compact ? "NameRow" : "StateRow");
        // The row is the only parent of the dot and of the text that sits beside it.
        float rowTop = compact ? pad + portraitSize + 4f : pad + portraitSize + 6f + 28f;
        SetRect(nameRow, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
            new Vector2(0f, -rowTop), new Vector2(width - 8f, compact ? 22f : 24f));
        ConfigureRow(nameRow);
        dot.SetParent(nameRow, false);
        dot.SetSiblingIndex(0);
        SetSize(dot, 12f, 12f);
        SetPreferred(dot.gameObject, 12f, 12f);
        Image dotImage = dot.GetComponent<Image>();
        dotImage.raycastTarget = false;

        if (compact)
        {
            name.SetParent(nameRow, false);
            name.SetSiblingIndex(1);
            Style(name.GetComponent<TMP_Text>(), TownRaidPreparationTextRole.Secondary, TextAlignmentOptions.Left);
            ConfigureLabel(name.GetComponent<TMP_Text>(), flexible: true);
            state.SetParent(root.transform, false);
            state.gameObject.SetActive(false);
            DestroyNamed(root.transform, "StateRow");
        }
        else
        {
            SetRect(name, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -(pad + portraitSize + 6f)), new Vector2(width - 16f, 26f));
            Style(name.GetComponent<TMP_Text>(), TownRaidPreparationTextRole.Body, TextAlignmentOptions.Center);
            ConfigureLabel(name.GetComponent<TMP_Text>(), flexible: false);
            state.SetParent(nameRow, false);
            state.SetSiblingIndex(1);
            Style(state.GetComponent<TMP_Text>(), TownRaidPreparationTextRole.Secondary, TextAlignmentOptions.Left);
            ConfigureLabel(state.GetComponent<TMP_Text>(), flexible: false);
        }

        // Host crown: a plain Image; the card view applies the procedural glyph at runtime.
        RectTransform host = (RectTransform)Deep(root.transform, "HostIndicator");
        foreach (Transform child in host.Cast<Transform>().ToArray()) UnityEngine.Object.DestroyImmediate(child.gameObject);
        SetRect(host, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f),
            new Vector2(-(pad + 4f), -(pad + 4f)), new Vector2(26f, 18f));
        Image crown = GetOrAdd<Image>(host.gameObject);
        crown.raycastTarget = false;
        crown.preserveAspect = true;
        crown.color = TownRaidPreparationTextStyle.Accent;
        host.gameObject.SetActive(false);

        // Equipment summary row: the slots are the hover and tooltip sources.
        RectTransform summary = (RectTransform)Deep(root.transform, "Summary");
        SetRect(summary, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0f, pad + 2f), new Vector2(140f, 40f));
        var hovers = new Dictionary<string, TownRaidPreparationEquipmentHover>();
        foreach (string slotName in new[] { "MainHandSlot", "OffHandSlot", "ArmorSlot" })
        {
            Transform slot = Deep(root.transform, slotName);
            Image slotImage = slot.GetComponent<Image>();
            slotImage.raycastTarget = true;
            foreach (Image icon in slot.GetComponentsInChildren<Image>(true))
            {
                if (icon != slotImage) icon.raycastTarget = false;
            }

            hovers[slotName] = GetOrAdd<TownRaidPreparationEquipmentHover>(slot.gameObject);
        }

        var view = root.GetComponent<TownRaidPreparationMemberCardView>();
        Set(view, "_summaryRoot", summary.gameObject);
        Set(view, "_stateIndicator", dotImage);
        Set(view, "_mainHandHover", hovers["MainHandSlot"]);
        Set(view, "_offHandHover", hovers["OffHandSlot"]);
        Set(view, "_armorHover", hovers["ArmorSlot"]);
    }

    // ------------------------------------------------------------------------------------------------ team box

    private static void AuthorTeamBox()
    {
        bool exists = AssetDatabase.LoadAssetAtPath<GameObject>(TeamBoxPath) != null;
        GameObject root = exists ? PrefabUtility.LoadPrefabContents(TeamBoxPath)
            : new GameObject("TownRaidPreparationTeamBox", typeof(RectTransform));
        try
        {
            while (root.transform.childCount > 0) UnityEngine.Object.DestroyImmediate(root.transform.GetChild(0).gameObject);
            // CanvasRenderer last: the Image components that depend on it are removed first.
            foreach (var component in root.GetComponents<Component>().Where(c => !(c is Transform))
                         .OrderBy(c => c is CanvasRenderer ? 1 : 0).ToArray())
            {
                if (!(component is RectTransform)) UnityEngine.Object.DestroyImmediate(component);
            }

            var rect = (RectTransform)root.transform;
            rect.sizeDelta = new Vector2(TeamBoxWidth, TeamBoxHeight);
            var background = AddImage(rect, root, "inner_thin_border", Color.white);
            var view = root.AddComponent<TownRaidPreparationTeamBoxView>();

            RectTransform header = NewRect(rect, "Header");
            SetRect(header, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -4f), new Vector2(-16f, 28f));
            var icon = NewImage(header, "KindIcon", null, TownRaidPreparationTextStyle.TextColor(TownRaidPreparationTextRole.Secondary));
            icon.preserveAspect = true;
            SetRect(icon.rectTransform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(4f, 0f), new Vector2(24f, 14f));
            TMP_Text kind = NewText(header, "Kind", TownRaidPreparationTextRole.Secondary, "Solo", TextAlignmentOptions.MidlineLeft);
            SetRect(kind.rectTransform, new Vector2(0f, 0f), new Vector2(0.5f, 1f), new Vector2(0f, 0.5f),
                new Vector2(34f, 0f), new Vector2(-34f, 0f));
            TMP_Text state = NewText(header, "State", TownRaidPreparationTextRole.Secondary, "Preparando", TextAlignmentOptions.MidlineRight);
            SetRect(state.rectTransform, new Vector2(0.5f, 0f), new Vector2(1f, 1f), new Vector2(1f, 0.5f),
                new Vector2(-4f, 0f), new Vector2(-8f, 0f));

            RectTransform members = NewRect(rect, "Members");
            members.anchorMin = Vector2.zero;
            members.anchorMax = Vector2.one;
            members.offsetMin = new Vector2(4f, 4f);
            members.offsetMax = new Vector2(-4f, -34f);
            var group = members.gameObject.AddComponent<HorizontalLayoutGroup>();
            group.spacing = 8f;
            group.childAlignment = TextAnchor.MiddleCenter;
            group.childControlWidth = false;
            group.childControlHeight = false;
            group.childForceExpandWidth = false;
            group.childForceExpandHeight = false;

            Set(view, "_kindIcon", icon);
            Set(view, "_kindText", kind);
            Set(view, "_stateText", state);
            Set(view, "_memberCardPrefab", AssetDatabase.LoadAssetAtPath<TownRaidPreparationMemberCardView>(CompactCardPath));
            Set(view, "_memberContainer", members);
            background.raycastTarget = false;

            PrefabUtility.SaveAsPrefabAsset(root, TeamBoxPath, out bool saved);
            if (!saved) throw new InvalidOperationException("Could not save " + TeamBoxPath);
        }
        finally
        {
            if (exists) PrefabUtility.UnloadPrefabContents(root);
            else UnityEngine.Object.DestroyImmediate(root);
        }
    }

    // ------------------------------------------------------------------------------------------------ view

    private static void AuthorView(GameObject root)
    {
        Transform panelRoot = Deep(root.transform, "RaidCodePanel")
            ?? throw new InvalidOperationException("RaidCodePanel missing.");

        // The inspection panel and the card viewport are replaced by tooltips and the waiting panel.
        DestroyNamed(root.transform, "MemberInspection");
        DestroyNamed(panelRoot, "MemberCardsViewport");
        foreach (string legacy in new[] { "Copiar código", "Ready", "Iniciar raid", "FriendlyFireToggle", "Abandonar preparacion" })
            DestroyNamed(panelRoot, legacy);

        // Both regions are rebuilt on every run, together with whatever the compact no-preparation controls used to be.
        DestroyNamed(panelRoot, "PreparationPanel");
        DestroyNamed(panelRoot, "NoPreparationPanel");
        foreach (string legacy in new[] { "Title", "RaidCodeInput", "StatusViewport", "Crear raid", "Reconectarse", "Abandonar", "Unirse con este código", "Cerrar" })
            DestroyNamed(panelRoot, legacy);
        var oldLayout = panelRoot.GetComponent<VerticalLayoutGroup>();
        if (oldLayout != null) UnityEngine.Object.DestroyImmediate(oldLayout);
        var oldImage = panelRoot.GetComponent<Image>();
        if (oldImage != null) UnityEngine.Object.DestroyImmediate(oldImage);

        var panelRect = (RectTransform)panelRoot;
        panelRect.anchorMin = Vector2.zero;
        panelRect.anchorMax = Vector2.one;
        panelRect.offsetMin = Vector2.zero;
        panelRect.offsetMax = Vector2.zero;

        var noPreparation = BuildNoPreparationPanel(panelRect);
        var waiting = BuildPreparationPanel(panelRect);
        waiting.gameObject.SetActive(false);

        var view = root.GetComponent<TownRaidPreparationView>();
        Set(view, "_promptRoot", Deep(root.transform, "InteractionPrompt").gameObject);
        Set(view, "_promptText", Deep(root.transform, "PromptText").GetComponent<TMP_Text>());
        Set(view, "_panelRoot", panelRoot.gameObject);
        Set(view, "_noPreparationPanel", noPreparation.gameObject);
        Set(view, "_noPreparationView", noPreparation);
        Set(view, "_preparationPanel", waiting.gameObject);
        Set(view, "_waitingPanel", waiting);
        Set(view, "_statusText", noPreparation.NoticeText);
        Set(view, "_codeInput", Deep(noPreparation.transform, "CodeInput").GetComponent<TMP_InputField>());
        Set(view, "_createButton", Deep(noPreparation.transform, "CreateButton").GetComponent<Button>());
        Set(view, "_joinButton", Deep(noPreparation.transform, "JoinButton").GetComponent<Button>());
        Set(view, "_reconnectButton", Deep(noPreparation.transform, "ReconnectButton").GetComponent<Button>());
        Set(view, "_discardReconnectButton", Deep(noPreparation.transform, "DiscardReconnectButton").GetComponent<Button>());
        Set(view, "_closeButton", Deep(noPreparation.transform, "CloseButton").GetComponent<Button>());

        // The shared tooltip stays last among the view's children so it draws above the panels.
        EquipmentTooltipView tooltip = AuthorTooltip(root);
        tooltip.transform.SetAsLastSibling();
        Set(waiting, "_tooltip", tooltip);
    }

    /// <summary>
    /// The preparation panel shows the same structured tooltip as the inventory and the stash (S3): a copy of the stash
    /// tooltip's hierarchy and configuration, clamped to this prefab's own canvas. A tooltip already structured is kept.
    /// </summary>
    private static EquipmentTooltipView AuthorTooltip(GameObject viewRoot)
    {
        Transform existing = Deep(viewRoot.transform, "EquipmentTooltip");
        EquipmentTooltipView current = existing != null ? existing.GetComponent<EquipmentTooltipView>() : null;
        if (current != null && new SerializedObject(current).FindProperty("_maxWidth").floatValue > 0f) return current;

        RectTransform canvasRoot = current != null
            ? (RectTransform)new SerializedObject(current).FindProperty("_canvasRoot").objectReferenceValue
            : (RectTransform)viewRoot.transform;
        GameObject source = PrefabUtility.LoadPrefabContents(TooltipSourcePath);
        try
        {
            Transform original = Deep(source.transform, "EquipmentTooltip")
                ?? throw new InvalidOperationException("EquipmentTooltip missing in " + TooltipSourcePath);
            GameObject clone = UnityEngine.Object.Instantiate(original.gameObject, viewRoot.transform, false);
            clone.name = "EquipmentTooltip";
            var tooltip = clone.GetComponent<EquipmentTooltipView>();
            Set(tooltip, "_canvasRoot", canvasRoot);
            if (existing != null) UnityEngine.Object.DestroyImmediate(existing.gameObject);
            return tooltip;
        }
        finally { PrefabUtility.UnloadPrefabContents(source); }
    }

    /// <summary>
    /// The no-preparation region (mockup 1 and 1b): header, notice line, the create and join columns (the join one with the
    /// six-cell code input), the reconnect actions that replace both, and the "Tu Party" block.
    /// </summary>
    private static TownRaidPreparationNoPreparationPanelView BuildNoPreparationPanel(RectTransform parent)
    {
        RectTransform panel = NewRect(parent, "NoPreparationPanel");
        SetRect(panel, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            Vector2.zero, new Vector2(NoPreparationWidth, NoPreparationHeight));
        AddImage(panel, panel.gameObject, "panel_main", Color.white).raycastTarget = true;
        var view = panel.gameObject.AddComponent<TownRaidPreparationNoPreparationPanelView>();

        RectTransform content = NewRect(panel, "Content");
        Fill(content);
        content.offsetMin = new Vector2(28f, 28f);
        content.offsetMax = new Vector2(-28f, -28f);
        AddVertical(content, 12f);

        // ---- header
        RectTransform header = NewLayoutRect(content, "Header", preferredHeight: 84f);
        TMP_Text title = NewText(header, "Title", TownRaidPreparationTextRole.Title, TownRaidPreparationPanelRules.Title, TextAlignmentOptions.TopLeft);
        SetRect(title.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), Vector2.zero, new Vector2(700f, 40f));
        TMP_Text subtitle = NewText(header, "Subtitle", TownRaidPreparationTextRole.Secondary,
            TownRaidPreparationNoPreparationRules.Subtitle, TextAlignmentOptions.TopLeft);
        SetRect(subtitle.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, -46f), new Vector2(700f, 24f));
        Button close = NewButton(header, "CloseButton", TownRaidPreparationPanelRules.CloseLabel,
            TownRaidPreparationButtonRole.Normal, TownRaidPreparationTextRole.Secondary, new Vector2(100f, 34f));
        SetRect((RectTransform)close.transform, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), Vector2.zero, new Vector2(100f, 34f));
        NewDivider(content, "HeaderDivider");

        // ---- notice line: refusals, cancellations and the awaiting-party lock (inactive until the view has one)
        RectTransform notice = NewLayoutRect(content, "Notice", preferredHeight: 52f);
        Image noticeIcon = NewImage(notice, "NoticeIcon", null, TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Pending));
        noticeIcon.preserveAspect = true;
        SetRect(noticeIcon.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, -4f), new Vector2(20f, 20f));
        TMP_Text noticeText = NewText(notice, "Notice", TownRaidPreparationTextRole.Body, "-", TextAlignmentOptions.TopLeft);
        noticeText.textWrappingMode = TextWrappingModes.Normal;
        Fill(noticeText.rectTransform);
        noticeText.rectTransform.offsetMin = new Vector2(32f, 0f);
        notice.gameObject.SetActive(false);

        // ---- columns
        RectTransform columns = NewRect(content, "Columns");
        SetPreferred(columns.gameObject, -1f, -1f, flexibleHeight: 1f);
        var columnsLayout = columns.gameObject.AddComponent<HorizontalLayoutGroup>();
        columnsLayout.spacing = 24f;
        columnsLayout.childControlWidth = true;
        columnsLayout.childControlHeight = true;
        columnsLayout.childForceExpandWidth = false;
        columnsLayout.childForceExpandHeight = true;

        RectTransform create = NewRect(columns, "CreateColumn");
        SetPreferred(create.gameObject, 440f, -1f);
        AddVertical(create, 10f);
        Image createIcon = NewColumnTitle(create, "CreateTitle", TownRaidPreparationNoPreparationRules.CreateTitle, withIcon: true);
        foreach (string line in TownRaidPreparationNoPreparationRules.CreateLines)
        {
            TMP_Text text = NewText(create, "CreateLine", TownRaidPreparationTextRole.Secondary, line, TextAlignmentOptions.TopLeft);
            text.textWrappingMode = TextWrappingModes.Normal;
        }

        RectTransform createSpacer = NewRect(create, "Spacer");
        SetPreferred(createSpacer.gameObject, -1f, -1f, flexibleHeight: 1f);
        Button createButton = NewButton(create, "CreateButton", TownRaidPreparationNoPreparationRules.CreateButtonLabel,
            TownRaidPreparationButtonRole.Primary, TownRaidPreparationTextRole.Body, new Vector2(0f, 56f));
        SetPreferred(createButton.gameObject, -1f, 56f);

        RectTransform columnDivider = NewRect(columns, "ColumnDivider");
        SetPreferred(columnDivider.gameObject, 2f, -1f);
        AddImage(columnDivider, columnDivider.gameObject, "divider_vertical", Color.white);

        RectTransform join = NewRect(columns, "JoinColumn");
        SetPreferred(join.gameObject, -1f, -1f, flexibleWidth: 1f);
        AddVertical(join, 10f);
        NewColumnTitle(join, "JoinTitle", TownRaidPreparationNoPreparationRules.JoinTitle, withIcon: false);
        TMP_Text codeLabel = NewText(join, "CodeLabel", TownRaidPreparationTextRole.Secondary,
            TownRaidPreparationNoPreparationRules.CodeLabel, TextAlignmentOptions.MidlineLeft);
        SetPreferred(codeLabel.gameObject, -1f, 24f);

        RectTransform codeRow = NewRect(join, "CodeRow");
        SetPreferred(codeRow.gameObject, -1f, CodeCellHeight + 4f);
        var cells = codeRow.gameObject.AddComponent<TownRaidPreparationCodeCellsView>();
        float cellsWidth = RaidCode.Length * CodeCellWidth + (RaidCode.Length - 1) * CodeCellSpacing;
        TMP_InputField input = NewCodeInput(codeRow, new Vector2(cellsWidth, CodeCellHeight));
        RectTransform cellsRow = NewRect(codeRow, "Cells");
        SetRect(cellsRow, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), Vector2.zero, new Vector2(cellsWidth, CodeCellHeight));
        var cellsLayout = cellsRow.gameObject.AddComponent<HorizontalLayoutGroup>();
        cellsLayout.spacing = CodeCellSpacing;
        cellsLayout.childAlignment = TextAnchor.MiddleLeft;
        cellsLayout.childControlWidth = false;
        cellsLayout.childControlHeight = false;
        cellsLayout.childForceExpandWidth = false;
        cellsLayout.childForceExpandHeight = false;
        var cellImages = new Image[RaidCode.Length];
        var cellDigits = new TMP_Text[RaidCode.Length];
        for (int index = 0; index < RaidCode.Length; index++)
        {
            cellImages[index] = NewImage(cellsRow, "Cell" + index, "slot_empty", Color.white);
            SetSize(cellImages[index].rectTransform, CodeCellWidth, CodeCellHeight);
            SetPreferred(cellImages[index].gameObject, CodeCellWidth, CodeCellHeight);
            cellDigits[index] = NewText(cellImages[index].transform, "Digit", TownRaidPreparationTextRole.Title, string.Empty, TextAlignmentOptions.Center);
            Fill(cellDigits[index].rectTransform);
        }

        TMP_Text helper = NewText(join, "CodeHelper", TownRaidPreparationTextRole.Caption,
            TownRaidPreparationNoPreparationRules.CodeHelper, TextAlignmentOptions.TopLeft);
        helper.textWrappingMode = TextWrappingModes.Normal;
        SetPreferred(helper.gameObject, -1f, 24f);
        RectTransform joinSpacer = NewRect(join, "Spacer");
        SetPreferred(joinSpacer.gameObject, -1f, -1f, flexibleHeight: 1f);
        Button joinButton = NewButton(join, "JoinButton", TownRaidPreparationNoPreparationRules.JoinButtonLabel,
            TownRaidPreparationButtonRole.Normal, TownRaidPreparationTextRole.Body, new Vector2(0f, 56f));
        SetPreferred(joinButton.gameObject, -1f, 56f);

        // ---- reconnect actions (replace the columns and the party block)
        RectTransform reconnect = NewRect(content, "Reconnect");
        SetPreferred(reconnect.gameObject, -1f, -1f, flexibleHeight: 1f);
        var reconnectLayout = reconnect.gameObject.AddComponent<HorizontalLayoutGroup>();
        reconnectLayout.spacing = 24f;
        reconnectLayout.childAlignment = TextAnchor.MiddleCenter;
        reconnectLayout.childControlWidth = true;
        reconnectLayout.childControlHeight = true;
        reconnectLayout.childForceExpandWidth = false;
        reconnectLayout.childForceExpandHeight = false;
        Button reconnectButton = NewButton(reconnect, "ReconnectButton", TownRaidPreparationNoPreparationRules.ReconnectLabel,
            TownRaidPreparationButtonRole.Primary, TownRaidPreparationTextRole.Body, new Vector2(300f, 56f));
        Button discardButton = NewButton(reconnect, "DiscardReconnectButton", TownRaidPreparationNoPreparationRules.DiscardReconnectLabel,
            TownRaidPreparationButtonRole.Destructive, TownRaidPreparationTextRole.Body, new Vector2(300f, 56f));
        reconnect.gameObject.SetActive(false);

        // ---- "Tu Party"
        // The divider belongs to the block, so hiding the block (reconnect, no Town party) hides both.
        RectTransform partyBlock = NewRect(content, "PartyBlock");
        SetPreferred(partyBlock.gameObject, -1f, 184f);
        AddVertical(partyBlock, 12f);
        NewDivider(partyBlock, "PartyDivider");
        RectTransform party = NewRect(partyBlock, "Party");
        SetPreferred(party.gameObject, -1f, 170f);
        AddImage(party, party.gameObject, "panel_secondary", Color.white);
        Image partyIcon = NewImage(party, "PartyKindIcon", null, TownRaidPreparationTextStyle.Accent);
        partyIcon.preserveAspect = true;
        SetRect(partyIcon.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(16f, -20f), new Vector2(24f, 14f));
        TMP_Text partyTitle = NewText(party, "PartyTitle", TownRaidPreparationTextRole.Body, TownRaidPreparationNoPreparationRules.PartyTitle, TextAlignmentOptions.MidlineLeft);
        partyTitle.color = TownRaidPreparationTextStyle.Accent;
        SetRect(partyTitle.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(48f, -12f), new Vector2(400f, 28f));
        TMP_Text headline = NewText(party, "PartyHeadline", TownRaidPreparationTextRole.Body, "Solo", TextAlignmentOptions.TopLeft);
        SetRect(headline.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(16f, -50f), new Vector2(560f, 28f));
        TMP_Text rule = NewText(party, "PartyRule", TownRaidPreparationTextRole.Secondary, TownRaidPreparationNoPreparationRules.PartyRule, TextAlignmentOptions.TopLeft);
        rule.textWrappingMode = TextWrappingModes.Normal;
        SetRect(rule.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(16f, -84f), new Vector2(560f, 64f));
        RectTransform partyCards = NewRect(party, "PartyCards");
        SetRect(partyCards, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-16f, 0f), new Vector2(340f, 150f));
        var partyCardsLayout = partyCards.gameObject.AddComponent<HorizontalLayoutGroup>();
        partyCardsLayout.spacing = 16f;
        partyCardsLayout.childAlignment = TextAnchor.MiddleRight;
        partyCardsLayout.childControlWidth = false;
        partyCardsLayout.childControlHeight = false;
        partyCardsLayout.childForceExpandWidth = false;
        partyCardsLayout.childForceExpandHeight = false;
        partyBlock.gameObject.SetActive(false);

        // ---- wiring
        Set(view, "_columnsRoot", columns.gameObject);
        Set(view, "_createIcon", createIcon);
        Set(view, "_reconnectRoot", reconnect.gameObject);
        Set(view, "_noticeRoot", notice.gameObject);
        Set(view, "_noticeIcon", noticeIcon);
        Set(view, "_noticeText", noticeText);
        Set(view, "_codeCells", cells);
        Set(view, "_codeHelperText", helper);
        Set(view, "_partyRoot", partyBlock.gameObject);
        Set(view, "_partyKindIcon", partyIcon);
        Set(view, "_partyHeadlineText", headline);
        Set(view, "_partyRuleText", rule);
        Set(view, "_partyCardContainer", partyCards);
        Set(view, "_partyCardPrefab", AssetDatabase.LoadAssetAtPath<TownRaidPreparationMemberCardView>(CompactCardPath));
        Set(cells, "_input", input);
        SetArray(cells, "_cells", cellImages);
        SetArray(cells, "_digits", cellDigits);
        Set(cells, "_emptySprite", _sprites["slot_empty"]);
        Set(cells, "_filledSprite", _sprites["slot_occupied"]);
        Set(cells, "_activeSprite", _sprites["slot_active"]);
        return view;
    }

    /// <summary>A gold column title; the optional glyph is a plain Image the panel view fills at runtime.</summary>
    private static Image NewColumnTitle(RectTransform parent, string name, string text, bool withIcon)
    {
        RectTransform row = NewRect(parent, name);
        SetPreferred(row.gameObject, -1f, 30f);
        ConfigureRow(row);
        Image glyph = null;
        if (withIcon)
        {
            glyph = NewImage(row, "Icon", null, TownRaidPreparationTextStyle.Accent);
            glyph.preserveAspect = true;
            SetPreferred(glyph.gameObject, 26f, 18f);
        }

        TMP_Text label = NewText(row, "Label", TownRaidPreparationTextRole.Body, text, TextAlignmentOptions.MidlineLeft);
        label.color = TownRaidPreparationTextStyle.Accent;
        ConfigureLabel(label, flexible: true);
        return glyph;
    }

    /// <summary>
    /// The text field that owns the typed code. It renders nothing itself (transparent text and caret, no selection
    /// colour): the six cells drawn over it show the digits, and clicking anywhere on the row focuses it.
    /// </summary>
    private static TMP_InputField NewCodeInput(RectTransform parent, Vector2 size)
    {
        RectTransform rect = NewRect(parent, "CodeInput");
        SetRect(rect, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), Vector2.zero, size);
        var hit = rect.gameObject.AddComponent<Image>();
        hit.color = new Color(0f, 0f, 0f, 0f);
        hit.raycastTarget = true;
        RectTransform area = NewRect(rect, "TextArea");
        Fill(area);
        area.gameObject.AddComponent<RectMask2D>();
        TMP_Text text = NewText(area, "Text", TownRaidPreparationTextRole.Body, string.Empty, TextAlignmentOptions.Left);
        text.color = new Color(1f, 1f, 1f, 0f);
        Fill(text.rectTransform);

        var input = rect.gameObject.AddComponent<TMP_InputField>();
        input.targetGraphic = hit;
        input.transition = Selectable.Transition.None;
        input.textViewport = area;
        input.textComponent = text;
        input.contentType = TMP_InputField.ContentType.IntegerNumber;
        input.lineType = TMP_InputField.LineType.SingleLine;
        input.characterLimit = RaidCode.Length;
        input.customCaretColor = true;
        input.caretColor = new Color(0f, 0f, 0f, 0f);
        input.selectionColor = new Color(0f, 0f, 0f, 0f);
        input.onFocusSelectAll = false;
        return input;
    }

    private static TownRaidPreparationWaitingPanelView BuildPreparationPanel(RectTransform parent)
    {
        RectTransform panel = NewRect(parent, "PreparationPanel");
        panel.anchorMin = Vector2.zero;
        panel.anchorMax = Vector2.one;
        panel.offsetMin = new Vector2(90f, 40f);
        panel.offsetMax = new Vector2(-90f, -40f);
        Image frame = AddImage(panel, panel.gameObject, "panel_main", Color.white);
        frame.raycastTarget = true;
        var view = panel.gameObject.AddComponent<TownRaidPreparationWaitingPanelView>();

        RectTransform content = NewRect(panel, "Content");
        var contentGroup = content.gameObject.AddComponent<CanvasGroup>();
        content.anchorMin = Vector2.zero;
        content.anchorMax = Vector2.one;
        content.offsetMin = new Vector2(24f, 24f);
        content.offsetMax = new Vector2(-24f, -24f);
        AddVertical(content, 12f);

        // ---- header
        RectTransform header = NewLayoutRect(content, "Header", preferredHeight: 92f);
        TMP_Text title = NewText(header, "Title", TownRaidPreparationTextRole.Title, TownRaidPreparationPanelRules.Title, TextAlignmentOptions.TopLeft);
        SetRect(title.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), Vector2.zero, new Vector2(780f, 40f));
        TMP_Text subtitle = NewText(header, "Subtitle", TownRaidPreparationTextRole.Secondary,
            TownRaidPreparationPanelRules.Subtitle(TownRaidPreparationRules.MaxMembers), TextAlignmentOptions.TopLeft);
        SetRect(subtitle.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, -46f), new Vector2(780f, 24f));

        RectTransform codeBlock = NewRect(header, "CodeBlock");
        SetRect(codeBlock, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(40f, 0f), new Vector2(340f, 76f));
        TMP_Text codeLabel = NewText(codeBlock, "CodeLabel", TownRaidPreparationTextRole.Caption, TownRaidPreparationPanelRules.CodeLabel, TextAlignmentOptions.TopLeft);
        SetRect(codeLabel.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), Vector2.zero, new Vector2(340f, 20f));
        RectTransform codeBox = NewRect(codeBlock, "CodeBox");
        SetRect(codeBox, new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f), Vector2.zero, new Vector2(200f, 48f));
        AddImage(codeBox, codeBox.gameObject, "inner_flat", Color.white);
        TMP_Text code = NewText(codeBox, "Code", TownRaidPreparationTextRole.Title, "482 913", TextAlignmentOptions.Center);
        Fill(code.rectTransform);
        Button copy = NewButton(codeBlock, "Copiar", TownRaidPreparationPanelRules.CopyLabel,
            TownRaidPreparationButtonRole.Normal, TownRaidPreparationTextRole.Body, new Vector2(128f, 48f));
        SetRect((RectTransform)copy.transform, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(1f, 0f), Vector2.zero, new Vector2(128f, 48f));

        Button close = NewButton(header, "Cerrar", TownRaidPreparationPanelRules.CloseLabel,
            TownRaidPreparationButtonRole.Normal, TownRaidPreparationTextRole.Secondary, new Vector2(100f, 34f));
        SetRect((RectTransform)close.transform, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), Vector2.zero, new Vector2(100f, 34f));

        RectTransform hostBlock = NewRect(header, "HostBlock");
        SetRect(hostBlock, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-116f, 0f), new Vector2(380f, 90f));
        RectTransform hostRow = NewRect(hostBlock, "HostRow");
        SetRect(hostRow, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), Vector2.zero, new Vector2(380f, 22f));
        ConfigureRow(hostRow);
        hostRow.GetComponent<HorizontalLayoutGroup>().childAlignment = TextAnchor.MiddleRight;
        Image crown = NewImage(hostRow, "Crown", null, TownRaidPreparationTextStyle.Accent);
        crown.preserveAspect = true;
        SetPreferred(crown.gameObject, 22f, 16f);
        TMP_Text hostLabel = NewText(hostRow, "HostLabel", TownRaidPreparationTextRole.Caption, TownRaidPreparationPanelRules.HostLabel, TextAlignmentOptions.MidlineRight);
        ConfigureLabel(hostLabel, flexible: false);
        TMP_Text hostName = NewText(hostBlock, "HostName", TownRaidPreparationTextRole.Body, "Host", TextAlignmentOptions.TopRight);
        hostName.color = TownRaidPreparationTextStyle.Accent;
        hostName.overflowMode = TextOverflowModes.Ellipsis;
        SetRect(hostName.rectTransform, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(0f, -26f), new Vector2(380f, 28f));
        TMP_Text hostCaption = NewText(hostBlock, "HostCaption", TownRaidPreparationTextRole.Caption, "Solo el Host puede iniciar", TextAlignmentOptions.TopRight);
        SetRect(hostCaption.rectTransform, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(0f, -58f), new Vector2(380f, 22f));

        NewDivider(content, "HeaderDivider");

        // ---- ready row
        RectTransform ready = NewLayoutRect(content, "ReadyRow", preferredHeight: 44f);
        TMP_Text readySummary = NewText(ready, "ReadySummary", TownRaidPreparationTextRole.Body, "0 de 0 listos", TextAlignmentOptions.MidlineLeft);
        SetRect(readySummary.rectTransform, new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 0.5f), Vector2.zero, new Vector2(240f, 0f));
        RectTransform segments = NewRect(ready, "Segments");
        segments.anchorMin = Vector2.zero;
        segments.anchorMax = Vector2.one;
        segments.offsetMin = new Vector2(260f, 0f);
        segments.offsetMax = new Vector2(-220f, 0f);
        var segmentLayout = segments.gameObject.AddComponent<HorizontalLayoutGroup>();
        segmentLayout.spacing = 6f;
        segmentLayout.childAlignment = TextAnchor.MiddleLeft;
        segmentLayout.childControlWidth = false;
        segmentLayout.childControlHeight = false;
        segmentLayout.childForceExpandWidth = false;
        segmentLayout.childForceExpandHeight = false;
        Image segmentTemplate = NewImage(segments, "SegmentTemplate", null, TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Pending));
        SetSize(segmentTemplate.rectTransform, 48f, 14f);
        RectTransform capacity = NewRect(ready, "Capacity");
        SetRect(capacity, new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(1f, 0.5f), Vector2.zero, new Vector2(210f, 0f));
        ConfigureRow(capacity);
        capacity.GetComponent<HorizontalLayoutGroup>().childAlignment = TextAnchor.MiddleRight;
        TMP_Text capacityLabel = NewText(capacity, "CapacityLabel", TownRaidPreparationTextRole.Caption, TownRaidPreparationPanelRules.CapacityLabel, TextAlignmentOptions.MidlineRight);
        ConfigureLabel(capacityLabel, flexible: false);
        TMP_Text capacityValue = NewText(capacity, "CapacityValue", TownRaidPreparationTextRole.Body, "0 / 16", TextAlignmentOptions.MidlineRight);
        ConfigureLabel(capacityValue, flexible: false);

        // ---- body
        RectTransform body = NewRect(content, "Body");
        SetPreferred(body.gameObject, -1f, -1f, flexibleHeight: 1f);
        var bodyLayout = body.gameObject.AddComponent<HorizontalLayoutGroup>();
        bodyLayout.spacing = 24f;
        bodyLayout.childControlWidth = true;
        bodyLayout.childControlHeight = true;
        bodyLayout.childForceExpandWidth = false;
        bodyLayout.childForceExpandHeight = true;

        RectTransform left = NewRect(body, "LeftColumn");
        SetPreferred(left.gameObject, 640f, -1f);
        AddVertical(left, 12f);

        RectTransform local = NewRect(left, "LocalTeam");
        SetPreferred(local.gameObject, -1f, -1f, flexibleHeight: 1f);
        AddImage(local, local.gameObject, "panel_secondary", Color.white);
        TMP_Text localTitle = NewText(local, "LocalTeamTitle", TownRaidPreparationTextRole.Body, TownRaidPreparationPanelRules.LocalTeamTitle, TextAlignmentOptions.MidlineLeft);
        localTitle.color = TownRaidPreparationTextStyle.Accent;
        SetRect(localTitle.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(40f, -10f), new Vector2(300f, 28f));
        Image localIcon = NewImage(local, "LocalTeamKindIcon", null, TownRaidPreparationTextStyle.Accent);
        localIcon.preserveAspect = true;
        SetRect(localIcon.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(14f, -17f), new Vector2(22f, 14f));
        TMP_Text localKind = NewText(local, "LocalTeamKind", TownRaidPreparationTextRole.Secondary, "Solo", TextAlignmentOptions.MidlineRight);
        SetRect(localKind.rectTransform, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-14f, -10f), new Vector2(160f, 28f));
        RectTransform cards = NewRect(local, "Cards");
        cards.anchorMin = Vector2.zero;
        cards.anchorMax = Vector2.one;
        cards.offsetMin = new Vector2(12f, 12f);
        cards.offsetMax = new Vector2(-12f, -44f);
        var cardsLayout = cards.gameObject.AddComponent<HorizontalLayoutGroup>();
        cardsLayout.spacing = 16f;
        cardsLayout.childAlignment = TextAnchor.MiddleCenter;
        cardsLayout.childControlWidth = false;
        cardsLayout.childControlHeight = false;
        cardsLayout.childForceExpandWidth = false;
        cardsLayout.childForceExpandHeight = false;

        RectTransform checklist = NewRect(left, "Checklist");
        SetPreferred(checklist.gameObject, -1f, 206f);
        AddImage(checklist, checklist.gameObject, "inner_flat", Color.white);
        TMP_Text checklistTitle = NewText(checklist, "ChecklistTitle", TownRaidPreparationTextRole.SectionHeader, TownRaidPreparationChecklistRules.Title, TextAlignmentOptions.MidlineLeft);
        SetRect(checklistTitle.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(14f, -10f), new Vector2(560f, 26f));
        var checklistIcons = new Image[4];
        var checklistTexts = new TMP_Text[4];
        for (int index = 0; index < 4; index++)
        {
            float y = -(44f + index * 36f);
            checklistIcons[index] = NewImage(checklist, "Icon" + index, null, TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Neutral));
            checklistIcons[index].preserveAspect = true;
            SetRect(checklistIcons[index].rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 0.5f), new Vector2(14f, y - 14f), new Vector2(18f, 18f));
            checklistTexts[index] = NewText(checklist, "Item" + index, TownRaidPreparationTextRole.Body, "-", TextAlignmentOptions.MidlineLeft);
            checklistTexts[index].overflowMode = TextOverflowModes.Ellipsis;
            SetRect(checklistTexts[index].rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 0.5f), new Vector2(42f, y - 14f), new Vector2(440f, 28f));
        }

        Button friendlyFire = NewButton(checklist, "FriendlyFireChange", TownRaidPreparationChecklistRules.ChangeLabel,
            TownRaidPreparationButtonRole.Normal, TownRaidPreparationTextRole.Secondary, new Vector2(120f, 32f));
        SetRect((RectTransform)friendlyFire.transform, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0.5f),
            new Vector2(-14f, -(44f + 3 * 36f) - 14f), new Vector2(120f, 32f));

        RectTransform right = NewRect(body, "RightColumn");
        SetPreferred(right.gameObject, -1f, -1f, flexibleWidth: 1f);
        AddVertical(right, 8f);
        RectTransform othersHeader = NewLayoutRect(right, "OthersHeader", preferredHeight: 28f);
        TMP_Text othersTitle = NewText(othersHeader, "OthersTitle", TownRaidPreparationTextRole.SectionHeader, TownRaidPreparationPanelRules.OtherTeamsTitle, TextAlignmentOptions.MidlineLeft);
        SetRect(othersTitle.rectTransform, new Vector2(0f, 0f), new Vector2(0.5f, 1f), new Vector2(0f, 0.5f), Vector2.zero, Vector2.zero);
        othersTitle.rectTransform.offsetMax = Vector2.zero;
        TMP_Text othersSummary = NewText(othersHeader, "OthersSummary", TownRaidPreparationTextRole.Secondary, "Sin otros equipos", TextAlignmentOptions.MidlineRight);
        SetRect(othersSummary.rectTransform, new Vector2(0.5f, 0f), new Vector2(1f, 1f), new Vector2(1f, 0.5f), Vector2.zero, Vector2.zero);

        RectTransform scrollArea = NewRect(right, "OthersScroll");
        SetPreferred(scrollArea.gameObject, -1f, -1f, flexibleHeight: 1f);
        Image scrollCatcher = scrollArea.gameObject.AddComponent<Image>();
        scrollCatcher.color = new Color(0f, 0f, 0f, 0f);
        scrollCatcher.raycastTarget = true;
        var scroll = scrollArea.gameObject.AddComponent<ScrollRect>();
        RectTransform viewport = NewRect(scrollArea, "Viewport");
        viewport.anchorMin = Vector2.zero;
        viewport.anchorMax = Vector2.one;
        viewport.offsetMin = Vector2.zero;
        viewport.offsetMax = new Vector2(-20f, 0f);
        viewport.gameObject.AddComponent<RectMask2D>();
        RectTransform contentGrid = NewRect(viewport, "Content");
        contentGrid.anchorMin = new Vector2(0f, 1f);
        contentGrid.anchorMax = new Vector2(1f, 1f);
        contentGrid.pivot = new Vector2(0.5f, 1f);
        contentGrid.offsetMin = Vector2.zero;
        contentGrid.offsetMax = Vector2.zero;
        var grid = contentGrid.gameObject.AddComponent<GridLayoutGroup>();
        grid.cellSize = new Vector2(TeamBoxWidth, TeamBoxHeight);
        grid.spacing = new Vector2(12f, 12f);
        grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        grid.constraintCount = 3;
        grid.startCorner = GridLayoutGroup.Corner.UpperLeft;
        grid.childAlignment = TextAnchor.UpperLeft;
        var fitter = contentGrid.gameObject.AddComponent<ContentSizeFitter>();
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;

        RectTransform scrollbarRect = NewRect(scrollArea, "Scrollbar");
        SetRect(scrollbarRect, new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(1f, 0.5f), Vector2.zero, new Vector2(14f, 0f));
        Image track = AddImage(scrollbarRect, scrollbarRect.gameObject, "scroll_track_vertical", Color.white);
        track.raycastTarget = true;
        RectTransform slidingArea = NewRect(scrollbarRect, "SlidingArea");
        Fill(slidingArea);
        slidingArea.offsetMin = new Vector2(0f, 4f);
        slidingArea.offsetMax = new Vector2(0f, -4f);
        RectTransform handle = NewRect(slidingArea, "Handle");
        handle.anchorMin = Vector2.zero;
        handle.anchorMax = Vector2.one;
        handle.offsetMin = Vector2.zero;
        handle.offsetMax = Vector2.zero;
        Image thumb = AddImage(handle, handle.gameObject, "scroll_thumb_vertical", Color.white);
        thumb.raycastTarget = true;
        var scrollbar = scrollbarRect.gameObject.AddComponent<Scrollbar>();
        scrollbar.targetGraphic = thumb;
        scrollbar.handleRect = handle;
        scrollbar.direction = Scrollbar.Direction.BottomToTop;
        scroll.viewport = viewport;
        scroll.content = contentGrid;
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 40f;
        scroll.verticalScrollbar = scrollbar;
        scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;

        // ---- footer
        NewDivider(content, "FooterDivider");
        RectTransform footer = NewLayoutRect(content, "Footer", preferredHeight: 112f);
        Image statusIcon = NewImage(footer, "StatusIcon", null, TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Pending));
        statusIcon.preserveAspect = true;
        SetRect(statusIcon.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, -8f), new Vector2(20f, 20f));
        TMP_Text status = NewText(footer, "Status", TownRaidPreparationTextRole.Body, "-", TextAlignmentOptions.TopLeft);
        status.textWrappingMode = TextWrappingModes.Normal;
        SetRect(status.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(32f, -6f), new Vector2(900f, 52f));
        TMP_Text caption = NewText(footer, "Caption", TownRaidPreparationTextRole.Caption, TownRaidPreparationFooterRules.Caption, TextAlignmentOptions.TopLeft);
        caption.textWrappingMode = TextWrappingModes.Normal;
        SetRect(caption.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, -66f), new Vector2(900f, 40f));

        RectTransform actions = NewRect(footer, "Actions");
        SetRect(actions, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), Vector2.zero, new Vector2(740f, 60f));
        var actionsLayout = actions.gameObject.AddComponent<HorizontalLayoutGroup>();
        actionsLayout.spacing = 12f;
        actionsLayout.childAlignment = TextAnchor.MiddleRight;
        actionsLayout.childControlWidth = true;
        actionsLayout.childControlHeight = true;
        actionsLayout.childForceExpandWidth = false;
        actionsLayout.childForceExpandHeight = false;
        Button leave = NewButton(actions, "Abandonar", TownRaidPreparationFooterRules.LeaveLabel,
            TownRaidPreparationButtonRole.Destructive, TownRaidPreparationTextRole.Body, new Vector2(190f, 56f));
        Button readyButton = NewButton(actions, "Estoy listo", TownRaidPreparationFooterRules.ReadyButtonLabel(false),
            TownRaidPreparationButtonRole.Normal, TownRaidPreparationTextRole.Body, new Vector2(220f, 56f));
        Button start = NewButton(actions, "Iniciar expedicion", TownRaidPreparationFooterRules.StartLabel,
            TownRaidPreparationButtonRole.Primary, TownRaidPreparationTextRole.Body, new Vector2(270f, 56f));
        RectTransform waitingForHost = NewRect(actions, "EsperandoAlHost");
        SetPreferred(waitingForHost.gameObject, 270f, 56f);
        AddImage(waitingForHost, waitingForHost.gameObject, "inner_flat", Color.white);
        TMP_Text waitingText = NewText(waitingForHost, "Label", TownRaidPreparationTextRole.Secondary, TownRaidPreparationFooterRules.WaitingForHostText, TextAlignmentOptions.Center);
        Fill(waitingText.rectTransform);
        waitingText.rectTransform.offsetMin = new Vector2(8f, 0f);
        waitingText.rectTransform.offsetMax = new Vector2(-8f, 0f);
        waitingForHost.gameObject.SetActive(false);

        // ---- wiring
        BuildLaunchOverlay(panel, view);
        BuildConnectingPanel(panel, view);

        Set(view, "_frame", frame);
        Set(view, "_contentRoot", content.gameObject);
        Set(view, "_contentGroup", contentGroup);
        Set(view, "_localTeamTitleText", localTitle);
        Set(view, "_otherTeamsTitleText", othersTitle);
        Set(view, "_captionText", caption);
        Set(view, "_compactCardPrefab", AssetDatabase.LoadAssetAtPath<TownRaidPreparationMemberCardView>(CompactCardPath));
        Set(view, "_codeText", code);
        Set(view, "_copyButton", copy);
        Set(view, "_closeButton", close);
        Set(view, "_hostCrown", crown);
        Set(view, "_hostNameText", hostName);
        Set(view, "_hostCaptionText", hostCaption);
        Set(view, "_readySummaryText", readySummary);
        Set(view, "_segmentContainer", segments);
        Set(view, "_segmentTemplate", segmentTemplate);
        Set(view, "_capacityValueText", capacityValue);
        Set(view, "_localTeamKindIcon", localIcon);
        Set(view, "_localTeamKindText", localKind);
        Set(view, "_localCardContainer", cards);
        Set(view, "_localCardPrefab", AssetDatabase.LoadAssetAtPath<TownRaidPreparationMemberCardView>(CardPath));
        SetArray(view, "_checklistIcons", checklistIcons);
        SetArray(view, "_checklistTexts", checklistTexts);
        Set(view, "_friendlyFireButton", friendlyFire);
        Set(view, "_otherTeamsSummaryText", othersSummary);
        Set(view, "_otherTeamsScroll", scroll);
        Set(view, "_otherTeamsContainer", contentGrid);
        Set(view, "_teamBoxPrefab", AssetDatabase.LoadAssetAtPath<TownRaidPreparationTeamBoxView>(TeamBoxPath));
        Set(view, "_statusIcon", statusIcon);
        Set(view, "_statusText", status);
        Set(view, "_leaveButton", leave);
        Set(view, "_readyButton", readyButton);
        Set(view, "_startButton", start);
        Set(view, "_waitingForHostRoot", waitingForHost.gameObject);

        return view;
    }

    /// <summary>"Iniciando la expedición" (mockup 6): a window over the dimmed panel with the fixed-teams count and progress.</summary>
    private static void BuildLaunchOverlay(RectTransform panel, TownRaidPreparationWaitingPanelView view)
    {
        // The veil that dims the locked content as a unit (never CanvasGroup alpha, which fades layered portraits per
        // graphic); it covers exactly the content area, sits above it and below the launch window, and swallows the pointer.
        RectTransform dim = NewRect(panel, "DimOverlay");
        dim.anchorMin = Vector2.zero;
        dim.anchorMax = Vector2.one;
        dim.offsetMin = new Vector2(24f, 24f);
        dim.offsetMax = new Vector2(-24f, -24f);
        Image dimImage = dim.gameObject.AddComponent<Image>();
        dimImage.color = new Color(0f, 0f, 0f, 0.55f);
        dimImage.raycastTarget = true;
        dim.gameObject.SetActive(false);
        Set(view, "_dimOverlay", dim.gameObject);

        RectTransform overlay = NewRect(panel, "LaunchOverlay");
        SetRect(overlay, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(760f, 320f));
        AddImage(overlay, overlay.gameObject, "panel_main", Color.white).raycastTarget = true;

        TMP_Text title = NewText(overlay, "Title", TownRaidPreparationTextRole.Title, TownRaidPreparationLaunchRules.Title, TextAlignmentOptions.Center);
        SetRect(title.rectTransform, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -28f), new Vector2(700f, 40f));
        TMP_Text teams = NewText(overlay, "Teams", TownRaidPreparationTextRole.Body, "-", TextAlignmentOptions.Center);
        SetRect(teams.rectTransform, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -88f), new Vector2(700f, 28f));
        TMP_Text progress = NewText(overlay, "Progress", TownRaidPreparationTextRole.Secondary, "-", TextAlignmentOptions.Center);
        SetRect(progress.rectTransform, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -126f), new Vector2(700f, 24f));
        RectTransform fill = NewProgressBar(overlay, new Vector2(0f, -170f), 640f);
        TMP_Text caption = NewText(overlay, "Caption", TownRaidPreparationTextRole.Caption, TownRaidPreparationLaunchRules.ConfirmCaption, TextAlignmentOptions.Center);
        SetRect(caption.rectTransform, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -236f), new Vector2(700f, 24f));
        overlay.gameObject.SetActive(false);

        Set(view, "_launchOverlay", overlay.gameObject);
        Set(view, "_launchTeamsText", teams);
        Set(view, "_launchProgressText", progress);
        Set(view, "_launchBarFill", fill);
    }

    /// <summary>"Conectando" (mockup 7): the small window that replaces the panel once every member confirmed.</summary>
    private static void BuildConnectingPanel(RectTransform panel, TownRaidPreparationWaitingPanelView view)
    {
        RectTransform root = NewRect(panel, "ConnectingPanel");
        SetRect(root, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(820f, 460f));
        AddImage(root, root.gameObject, "panel_main", Color.white).raycastTarget = true;

        TMP_Text title = NewText(root, "Title", TownRaidPreparationTextRole.Title, TownRaidPreparationLaunchRules.ConnectingTitle, TextAlignmentOptions.TopLeft);
        SetRect(title.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(32f, -26f), new Vector2(700f, 40f));
        TMP_Text subtitle = NewText(root, "Subtitle", TownRaidPreparationTextRole.Secondary, "-", TextAlignmentOptions.TopLeft);
        SetRect(subtitle.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(32f, -72f), new Vector2(700f, 24f));

        RectTransform team = NewRect(root, "Team");
        SetRect(team, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(32f, -116f), new Vector2(360f, 200f));
        AddImage(team, team.gameObject, "inner_thin_border", Color.white);
        TMP_Text teamTitle = NewText(team, "TeamTitle", TownRaidPreparationTextRole.Body, TownRaidPreparationLaunchRules.LocalTeamFixedTitle, TextAlignmentOptions.MidlineLeft);
        teamTitle.color = TownRaidPreparationTextStyle.Accent;
        SetRect(teamTitle.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(14f, -10f), new Vector2(330f, 28f));
        RectTransform cards = NewRect(team, "Cards");
        Fill(cards);
        cards.offsetMin = new Vector2(12f, 12f);
        cards.offsetMax = new Vector2(-12f, -44f);
        var cardsLayout = cards.gameObject.AddComponent<HorizontalLayoutGroup>();
        cardsLayout.spacing = 16f;
        cardsLayout.childAlignment = TextAnchor.MiddleCenter;
        cardsLayout.childControlWidth = false;
        cardsLayout.childControlHeight = false;
        cardsLayout.childForceExpandWidth = false;
        cardsLayout.childForceExpandHeight = false;

        TMP_Text progressTitle = NewText(root, "ProgressTitle", TownRaidPreparationTextRole.SectionHeader, TownRaidPreparationLaunchRules.ProgressTitle, TextAlignmentOptions.MidlineLeft);
        SetRect(progressTitle.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(430f, -116f), new Vector2(340f, 26f));
        var icons = new Image[3];
        var texts = new TMP_Text[3];
        for (int index = 0; index < 3; index++)
        {
            float y = -(156f + index * 44f);
            icons[index] = NewImage(root, "Icon" + index, null, TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Neutral));
            icons[index].preserveAspect = true;
            SetRect(icons[index].rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 0.5f), new Vector2(430f, y - 14f), new Vector2(18f, 18f));
            texts[index] = NewText(root, "Item" + index, TownRaidPreparationTextRole.Body, "-", TextAlignmentOptions.MidlineLeft);
            texts[index].overflowMode = TextOverflowModes.Ellipsis;
            SetRect(texts[index].rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 0.5f), new Vector2(458f, y - 14f), new Vector2(340f, 28f));
        }

        RectTransform fill = NewProgressBar(root, new Vector2(0f, -338f), 756f);
        TMP_Text connected = NewText(root, "Connected", TownRaidPreparationTextRole.Caption, TownRaidPreparationLaunchRules.ConnectedCaption, TextAlignmentOptions.Center);
        SetRect(connected.rectTransform, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -386f), new Vector2(760f, 24f));
        TMP_Text noActions = NewText(root, "NoActions", TownRaidPreparationTextRole.Caption, TownRaidPreparationLaunchRules.NoActionsCaption, TextAlignmentOptions.Center);
        SetRect(noActions.rectTransform, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -414f), new Vector2(760f, 24f));
        root.gameObject.SetActive(false);

        Set(view, "_connectingRoot", root.gameObject);
        Set(view, "_connectingSubtitleText", subtitle);
        Set(view, "_connectingCardContainer", cards);
        SetArray(view, "_connectingIcons", icons);
        SetArray(view, "_connectingTexts", texts);
        Set(view, "_connectingBarFill", fill);
    }

    /// <summary>A Charcoal track with a flat accent fill (the view drives the fill's right anchor); returns the fill.</summary>
    private static RectTransform NewProgressBar(RectTransform parent, Vector2 position, float width)
    {
        RectTransform track = NewRect(parent, "BarTrack");
        SetRect(track, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), position, new Vector2(width, 24f));
        AddImage(track, track.gameObject, "inner_flat", Color.white);
        RectTransform inset = NewRect(track, "Inset");
        Fill(inset);
        inset.offsetMin = new Vector2(4f, 4f);
        inset.offsetMax = new Vector2(-4f, -4f);
        Image fill = NewImage(inset, "Fill", null, TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Ready));
        Fill(fill.rectTransform);
        return fill.rectTransform;
    }

    // ------------------------------------------------------------------------------------------------ builders

    private static VerticalLayoutGroup AddVertical(RectTransform target, float spacing)
    {
        var layout = target.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.spacing = spacing;
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        return layout;
    }

    private static RectTransform NewLayoutRect(Transform parent, string name, float preferredHeight)
    {
        RectTransform rect = NewRect(parent, name);
        SetPreferred(rect.gameObject, -1f, preferredHeight);
        return rect;
    }

    private static void NewDivider(Transform parent, string name)
    {
        RectTransform divider = NewRect(parent, name);
        SetPreferred(divider.gameObject, -1f, 2f);
        AddImage(divider, divider.gameObject, "divider_horizontal", Color.white);
    }

    private static Button NewButton(Transform parent, string name, string label, TownRaidPreparationButtonRole role,
        TownRaidPreparationTextRole textRole, Vector2 size)
    {
        RectTransform rect = NewRect(parent, name);
        rect.sizeDelta = size;
        SetPreferred(rect.gameObject, size.x, size.y);
        Image image = AddImage(rect, rect.gameObject, "button_normal", Color.white);
        image.raycastTarget = true;
        var button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        button.transition = Selectable.Transition.SpriteSwap;
        button.spriteState = new SpriteState
        {
            highlightedSprite = _sprites["button_highlighted"],
            pressedSprite = _sprites["button_pressed"],
            selectedSprite = _sprites["button_selected"],
            disabledSprite = _sprites["button_disabled"]
        };
        rect.gameObject.AddComponent<UiButtonFeedback>();
        TMP_Text text = NewText(rect, "Label", textRole, label, TextAlignmentOptions.Center);
        Fill(text.rectTransform);
        text.rectTransform.offsetMin = new Vector2(8f, 0f);
        text.rectTransform.offsetMax = new Vector2(-8f, 0f);
        text.color = TownRaidPreparationButtonStyle.LabelColor(role, true);
        var style = rect.gameObject.AddComponent<TownRaidPreparationButtonStyle>();
        SetEnum(style, "_role", (int)role);
        Set(style, "_label", text);
        return button;
    }

    private static TMP_Text NewText(Transform parent, string name, TownRaidPreparationTextRole role, string text, TextAlignmentOptions alignment)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
        go.transform.SetParent(parent, false);
        var tmp = go.GetComponent<TextMeshProUGUI>();
        tmp.font = _font;
        tmp.text = text;
        Style(tmp, role, alignment);
        tmp.raycastTarget = false;
        tmp.overflowMode = TextOverflowModes.Overflow;
        tmp.textWrappingMode = TextWrappingModes.NoWrap;
        return tmp;
    }

    private static void Style(TMP_Text text, TownRaidPreparationTextRole role, TextAlignmentOptions alignment)
    {
        TownRaidPreparationTextStyle.Apply(text, role);
        text.alignment = alignment;
        text.raycastTarget = false;
    }

    private static void ConfigureLabel(TMP_Text text, bool flexible)
    {
        text.overflowMode = TextOverflowModes.Ellipsis;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        LayoutElement element = GetOrAdd<LayoutElement>(text.gameObject);
        element.flexibleWidth = flexible ? 1f : -1f;
        element.minWidth = 0f;
    }

    private static void ConfigureRow(RectTransform row)
    {
        var layout = GetOrAdd<HorizontalLayoutGroup>(row.gameObject);
        layout.spacing = 6f;
        layout.childAlignment = TextAnchor.MiddleCenter;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = false;
    }

    private static RectTransform NewDot(Transform parent)
    {
        Image dot = NewImage(parent, "StateDot", null, Color.white);
        return dot.rectTransform;
    }

    private static RectTransform NewRow(Transform parent, string name)
    {
        RectTransform row = NewRect(parent, name);
        ConfigureRow(row);
        return row;
    }

    private static Image NewImage(Transform parent, string name, string sprite, Color color)
    {
        RectTransform rect = NewRect(parent, name);
        Image image = rect.gameObject.AddComponent<Image>();
        if (sprite != null) SetSprite(image, sprite, Image.Type.Sliced);
        image.color = color;
        image.raycastTarget = false;
        return image;
    }

    private static Image AddImage(RectTransform rect, GameObject target, string sprite, Color color)
    {
        Image image = GetOrAdd<Image>(target);
        SetSprite(image, sprite, Image.Type.Sliced);
        image.color = color;
        image.raycastTarget = false;
        return image;
    }

    private static void SetSprite(Image image, string sprite, Image.Type type)
    {
        image.sprite = _sprites[sprite];
        image.type = type;
        image.pixelsPerUnitMultiplier = 1f;
        image.preserveAspect = false;
    }

    private static RectTransform NewRect(Transform parent, string name)
    {
        var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
        rect.SetParent(parent, false);
        return rect;
    }

    private static void SetRect(RectTransform rect, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 position, Vector2 size)
    {
        rect.anchorMin = anchorMin;
        rect.anchorMax = anchorMax;
        rect.pivot = pivot;
        rect.sizeDelta = size;
        rect.anchoredPosition = position;
    }

    private static T GetOrAdd<T>(GameObject target) where T : Component =>
        target.TryGetComponent(out T existing) ? existing : target.AddComponent<T>();

    private static void SetSize(RectTransform rect, float width, float height) => rect.sizeDelta = new Vector2(width, height);

    private static void Fill(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
    }

    private static void SetPreferred(GameObject target, float width, float height, float flexibleWidth = -1f, float flexibleHeight = -1f)
    {
        LayoutElement element = GetOrAdd<LayoutElement>(target);
        element.preferredWidth = width;
        element.preferredHeight = height;
        // A sized element must not inherit the flexible share its layout group would otherwise hand it.
        element.flexibleWidth = flexibleWidth >= 0f ? flexibleWidth : width >= 0f ? 0f : -1f;
        element.flexibleHeight = flexibleHeight >= 0f ? flexibleHeight : height >= 0f ? 0f : -1f;
    }

    private static Transform Deep(Transform root, string name)
    {
        if (root.name == name) return root;
        foreach (Transform child in root)
        {
            Transform found = Deep(child, name);
            if (found != null) return found;
        }

        return null;
    }

    private static void DestroyNamed(Transform root, string name)
    {
        Transform target = Deep(root, name);
        if (target != null && target != root) UnityEngine.Object.DestroyImmediate(target.gameObject);
    }

    private static void Edit(string path, Action<GameObject> edit)
    {
        GameObject root = PrefabUtility.LoadPrefabContents(path);
        try
        {
            edit(root);
            PrefabUtility.SaveAsPrefabAsset(root, path, out bool saved);
            if (!saved) throw new InvalidOperationException("Could not save " + path);
        }
        finally { PrefabUtility.UnloadPrefabContents(root); }
    }

    private static void Set(UnityEngine.Object target, string field, UnityEngine.Object value)
    {
        var serialized = new SerializedObject(target);
        SerializedProperty property = serialized.FindProperty(field)
            ?? throw new InvalidOperationException($"{target.GetType().Name}.{field} missing.");
        property.objectReferenceValue = value;
        serialized.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void SetEnum(UnityEngine.Object target, string field, int value)
    {
        var serialized = new SerializedObject(target);
        serialized.FindProperty(field).enumValueIndex = value;
        serialized.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void SetArray(UnityEngine.Object target, string field, UnityEngine.Object[] values)
    {
        var serialized = new SerializedObject(target);
        SerializedProperty array = serialized.FindProperty(field)
            ?? throw new InvalidOperationException($"{target.GetType().Name}.{field} missing.");
        array.arraySize = values.Length;
        for (int index = 0; index < values.Length; index++)
            array.GetArrayElementAtIndex(index).objectReferenceValue = values[index];
        serialized.ApplyModifiedPropertiesWithoutUndo();
    }
}
#endif
