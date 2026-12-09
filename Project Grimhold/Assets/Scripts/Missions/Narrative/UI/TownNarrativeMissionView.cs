using System;
using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Runtime detail & action panel for NPC narrative missions (US-100 / TASK-381).
/// Shows mission title, [PLACEHOLDER] indicator, description, objectives/progress, rewards,
/// feedback errors, and Accept / Abandon / Claim retry controls according to chain state.
/// </summary>
[DisallowMultipleComponent]
public sealed class TownNarrativeMissionView : MonoBehaviour
{
    private const int OverlaySortingOrder = 107;

    private GameObject _root;
    private TMP_Text _chainHeaderText;
    private TMP_Text _missionTitleText;
    private TMP_Text _rankAndStepText;
    private TMP_Text _descriptionText;
    private TMP_Text _objectivesText;
    private TMP_Text _rewardsText;
    private TMP_Text _feedbackText;

    private Button _acceptButton;
    private Button _abandonButton;
    private Button _claimButton;
    private Button _closeButton;

    private MissionDefinition _currentMission;

    public bool IsOpen => _root != null && _root.activeSelf;
    public MissionDefinition CurrentMission => _currentMission;
    public string FeedbackText => _feedbackText != null ? _feedbackText.text : string.Empty;

    public event Action<MissionDefinition> AcceptRequested;
    public event Action<MissionDefinition> AbandonRequested;
    public event Action<MissionDefinition> ClaimRequested;
    public event Action CloseRequested;

    public static TownNarrativeMissionView Create(Transform parent)
    {
        var host = new GameObject("TownNarrativeMissionUI");
        if (parent != null)
        {
            host.transform.SetParent(parent, false);
        }

        var canvas = host.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = OverlaySortingOrder;
        var scaler = host.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        host.AddComponent<GraphicRaycaster>();

        var view = host.AddComponent<TownNarrativeMissionView>();
        view.BuildUi(host.transform);
        view.Close();
        return view;
    }

    public void Present(
        NarrativeChainStatus status,
        bool canAccept,
        string unavailableReason = null,
        string feedbackMessage = null,
        bool feedbackIsError = false)
    {
        if (_root == null || status.CurrentMission == null)
        {
            return;
        }

        _currentMission = status.CurrentMission;
        MissionDefinition def = status.CurrentMission;
        MissionInstanceState instance = status.ActiveInstance;

        string chainName = !string.IsNullOrWhiteSpace(status.Chain?.DisplayName)
            ? status.Chain.DisplayName
            : "Misión Narrativa";
        string placeholderBadge = status.Chain != null && status.Chain.IsPlaceholder
            ? " <color=#FFD166>[PLACEHOLDER]</color>"
            : string.Empty;
        _chainHeaderText.text = $"{chainName}{placeholderBadge} — Paso {status.CurrentStepIndex + 1} de {status.TotalSteps}";

        _missionTitleText.text = def.Title;
        _rankAndStepText.text = $"Rango requerido: {def.RankRequired}   |   Estado: {FormatStateLabel(status.State)}";
        _descriptionText.text = string.IsNullOrWhiteSpace(def.Description) ? "Sin descripción." : def.Description;
        _objectivesText.text = FormatObjectives(def, instance);
        _rewardsText.text = FormatRewards(def);

        bool showOffer = status.State == NarrativeChainState.SinIniciar ||
                         status.State == NarrativeChainState.SiguientePasoDisponible;
        bool showActive = status.State == NarrativeChainState.MisionActiva;
        bool showClaim = status.State == NarrativeChainState.ListaParaReclamar;

        _acceptButton.gameObject.SetActive(showOffer);
        _acceptButton.interactable = showOffer && canAccept;

        _abandonButton.gameObject.SetActive(showActive);
        _abandonButton.interactable = showActive;

        _claimButton.gameObject.SetActive(showClaim);
        _claimButton.interactable = showClaim;

        if (!string.IsNullOrEmpty(feedbackMessage))
        {
            SetFeedback(feedbackMessage, feedbackIsError);
        }
        else if (showOffer && !canAccept && !string.IsNullOrEmpty(unavailableReason))
        {
            SetFeedback(unavailableReason, true);
        }
        else
        {
            SetFeedback(string.Empty, false);
        }

        _root.SetActive(true);
    }

    public void SetFeedback(string message, bool isError)
    {
        if (_feedbackText == null) return;
        _feedbackText.text = message ?? string.Empty;
        _feedbackText.color = isError
            ? new Color(1f, 0.45f, 0.45f, 1f)
            : new Color(0.48f, 0.95f, 0.55f, 1f);
    }

    public void SetClaimInteractable(bool interactable)
    {
        if (_claimButton != null)
        {
            _claimButton.interactable = interactable;
        }
    }

    public void Close()
    {
        _currentMission = null;
        if (_root != null)
        {
            _root.SetActive(false);
        }
    }

    private static string FormatStateLabel(NarrativeChainState state) => state switch
    {
        NarrativeChainState.SinIniciar => "Disponible",
        NarrativeChainState.SiguientePasoDisponible => "Siguiente capítulo disponible",
        NarrativeChainState.MisionActiva => "En curso",
        NarrativeChainState.ListaParaReclamar => "Lista para reclamar",
        NarrativeChainState.Completada => "Completada",
        _ => state.ToString()
    };

    private static string FormatObjectives(MissionDefinition def, MissionInstanceState instance)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<b>Objetivos:</b>");
        if (def.Phases == null || def.Phases.Count == 0)
        {
            sb.Append("• Sin objetivos configurados.");
            return sb.ToString();
        }

        for (int phaseIdx = 0; phaseIdx < def.Phases.Count; phaseIdx++)
        {
            var phase = def.Phases[phaseIdx];
            if (phase?.Objectives == null) continue;

            for (int objIdx = 0; objIdx < phase.Objectives.Count; objIdx++)
            {
                var obj = phase.Objectives[objIdx];
                if (obj == null) continue;

                int current = 0;
                bool done = false;
                if (instance != null)
                {
                    if (instance.State == MissionState.PendienteDeReclamar ||
                        instance.State == MissionState.Reclamada ||
                        phaseIdx < instance.CurrentPhaseIndex)
                    {
                        current = obj.Condition.RequiredAmount;
                        done = true;
                    }
                    else if (phaseIdx == instance.CurrentPhaseIndex &&
                             instance.ObjectiveProgress != null &&
                             instance.ObjectiveProgress.TryGetValue(objIdx, out var prog))
                    {
                        current = prog.CurrentAmount;
                        done = current >= obj.Condition.RequiredAmount;
                    }
                }

                string prefix = done ? "<color=#6EE7B7>[X]</color>" : "[ ]";
                string target = string.IsNullOrWhiteSpace(obj.Condition.TargetId) ? string.Empty : $" {obj.Condition.TargetId}";
                sb.AppendLine($"{prefix} Fase {phaseIdx + 1}: {obj.Family}{target} ({Math.Min(current, obj.Condition.RequiredAmount)}/{obj.Condition.RequiredAmount})");
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static string FormatRewards(MissionDefinition def)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<b>Recompensas:</b>");
        if (def.Rewards == null || def.Rewards.Count == 0)
        {
            sb.Append("• Sin recompensas configuradas.");
            return sb.ToString();
        }

        for (int i = 0; i < def.Rewards.Count; i++)
        {
            var rew = def.Rewards[i];
            string label = rew.Type switch
            {
                RewardDefinition.RewardType.Gold => $"{rew.Amount} Oro",
                RewardDefinition.RewardType.Experience => $"{rew.Amount} XP",
                RewardDefinition.RewardType.GuildReputation => $"{rew.Amount} Reputación de gremio",
                RewardDefinition.RewardType.RandomGem => $"{rew.Amount}x Gema aleatoria ({rew.ReferenceId})",
                _ => string.IsNullOrWhiteSpace(rew.ReferenceId) ? $"{rew.Amount}x {rew.Type}" : $"{rew.Amount}x {rew.Type} ({rew.ReferenceId})"
            };
            sb.AppendLine($"• {label}");
        }

        return sb.ToString().TrimEnd();
    }

    private void BuildUi(Transform canvasTransform)
    {
        var backdrop = TownNpcInteractionChoiceView.CreatePanel("Backdrop", canvasTransform, new Color(0f, 0f, 0f, 0.55f));
        TownNpcInteractionChoiceView.StretchFull(backdrop.GetComponent<RectTransform>());
        _root = backdrop;

        var card = TownNpcInteractionChoiceView.CreatePanel("MissionCard", backdrop.transform, new Color(0.10f, 0.11f, 0.15f, 0.97f));
        var cardRect = card.GetComponent<RectTransform>();
        cardRect.anchorMin = new Vector2(0.5f, 0.5f);
        cardRect.anchorMax = new Vector2(0.5f, 0.5f);
        cardRect.pivot = new Vector2(0.5f, 0.5f);
        cardRect.sizeDelta = new Vector2(620f, 540f);

        var outline = card.AddComponent<Outline>();
        outline.effectColor = new Color(0.72f, 0.58f, 0.34f, 0.9f);
        outline.effectDistance = new Vector2(2f, -2f);

        var layout = card.AddComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(28, 28, 24, 24);
        layout.spacing = 10f;
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = false;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        _chainHeaderText = TownNpcInteractionChoiceView.CreateText("ChainHeader", card.transform, 15, FontStyles.Bold, new Color(0.82f, 0.72f, 0.48f, 1f), 22f);
        _chainHeaderText.alignment = TextAlignmentOptions.Left;

        _missionTitleText = TownNpcInteractionChoiceView.CreateText("MissionTitle", card.transform, 24, FontStyles.Bold, new Color(0.96f, 0.93f, 0.84f, 1f), 34f);
        _missionTitleText.alignment = TextAlignmentOptions.Left;

        _rankAndStepText = TownNpcInteractionChoiceView.CreateText("RankAndStep", card.transform, 14, FontStyles.Normal, new Color(0.72f, 0.76f, 0.84f, 1f), 22f);
        _rankAndStepText.alignment = TextAlignmentOptions.Left;

        _descriptionText = TownNpcInteractionChoiceView.CreateText("Description", card.transform, 16, FontStyles.Normal, new Color(0.90f, 0.91f, 0.94f, 1f), 86f);
        _descriptionText.alignment = TextAlignmentOptions.TopLeft;

        _objectivesText = TownNpcInteractionChoiceView.CreateText("Objectives", card.transform, 15, FontStyles.Normal, new Color(0.86f, 0.92f, 0.88f, 1f), 86f);
        _objectivesText.alignment = TextAlignmentOptions.TopLeft;

        _rewardsText = TownNpcInteractionChoiceView.CreateText("Rewards", card.transform, 15, FontStyles.Normal, new Color(0.96f, 0.86f, 0.58f, 1f), 78f);
        _rewardsText.alignment = TextAlignmentOptions.TopLeft;

        _feedbackText = TownNpcInteractionChoiceView.CreateText("Feedback", card.transform, 14, FontStyles.Bold, new Color(1f, 0.45f, 0.45f, 1f), 38f);
        _feedbackText.alignment = TextAlignmentOptions.Center;

        var buttonsRow = new GameObject("ButtonsRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
        buttonsRow.transform.SetParent(card.transform, false);
        buttonsRow.GetComponent<LayoutElement>().preferredHeight = 46f;
        var rowLayout = buttonsRow.GetComponent<HorizontalLayoutGroup>();
        rowLayout.spacing = 12f;
        rowLayout.childControlWidth = true;
        rowLayout.childControlHeight = true;
        rowLayout.childForceExpandWidth = true;

        TMP_Text acceptLabel;
        (_acceptButton, acceptLabel) = TownNpcInteractionChoiceView.CreateButton("AcceptButton", buttonsRow.transform, new Color(0.18f, 0.46f, 0.28f, 1f), 46f);
        acceptLabel.text = "Aceptar misión";
        _acceptButton.onClick.AddListener(() =>
        {
            if (_currentMission != null) AcceptRequested?.Invoke(_currentMission);
        });

        TMP_Text abandonLabel;
        (_abandonButton, abandonLabel) = TownNpcInteractionChoiceView.CreateButton("AbandonButton", buttonsRow.transform, new Color(0.55f, 0.22f, 0.20f, 1f), 46f);
        abandonLabel.text = "Abandonar misión";
        _abandonButton.onClick.AddListener(() =>
        {
            if (_currentMission != null) AbandonRequested?.Invoke(_currentMission);
        });

        TMP_Text claimLabel;
        (_claimButton, claimLabel) = TownNpcInteractionChoiceView.CreateButton("ClaimButton", buttonsRow.transform, new Color(0.58f, 0.44f, 0.14f, 1f), 46f);
        claimLabel.text = "Reclamar recompensas";
        _claimButton.onClick.AddListener(() =>
        {
            if (_currentMission != null) ClaimRequested?.Invoke(_currentMission);
        });

        TMP_Text closeLabel;
        (_closeButton, closeLabel) = TownNpcInteractionChoiceView.CreateButton("CloseButton", buttonsRow.transform, new Color(0.24f, 0.25f, 0.30f, 1f), 46f);
        closeLabel.text = "Cerrar";
        _closeButton.onClick.AddListener(() => CloseRequested?.Invoke());
    }
}
