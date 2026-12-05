using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// One box of "LOS DEMÁS EQUIPOS": the team kind and readiness in its header and one compact member card per
/// member. Pooled by the panel; cards are created on first use and reused afterwards.
/// </summary>
[DisallowMultipleComponent]
public sealed class TownRaidPreparationTeamBoxView : MonoBehaviour
{
    [SerializeField] private Image _kindIcon;
    [SerializeField] private TMP_Text _kindText;
    [SerializeField] private TMP_Text _stateText;
    [SerializeField] private TownRaidPreparationMemberCardView _memberCardPrefab;
    [SerializeField] private RectTransform _memberContainer;

    private readonly List<TownRaidPreparationMemberCardView> _cards = new();
    private bool _configurationErrorLogged;

    public event Action<TownRaidPreparationEquipmentHover> EquipmentHoverStarted;
    public event Action<TownRaidPreparationEquipmentHover> EquipmentHoverEnded;

    public int ActiveCardCount
    {
        get
        {
            int count = 0;
            for (int index = 0; index < _cards.Count; index++)
            {
                if (_cards[index].gameObject.activeSelf) count++;
            }

            return count;
        }
    }

    public void Present(in TownRaidPreparationTeam team)
    {
        if (_kindIcon == null || _kindText == null || _stateText == null ||
            _memberCardPrefab == null || _memberContainer == null)
        {
            if (!_configurationErrorLogged)
            {
                Debug.LogError("TownRaidPreparationTeamBoxView requires its kind icon, texts, member card prefab and member container.", this);
                _configurationErrorLogged = true;
            }

            return;
        }

        _kindIcon.sprite = TownRaidPreparationIcons.ForTeamKind(team.Kind);
        _kindText.text = TownRaidPreparationPanelRules.TeamKindLabel(team.Kind);
        _stateText.text = TownRaidPreparationPanelRules.TeamStateText(team);
        _stateText.color = TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationPanelRules.TeamStateTone(team));

        IReadOnlyList<TownRaidPreparationPresentation.Member> members = team.Members;
        for (int index = 0; index < members.Count; index++)
        {
            if (index == _cards.Count)
            {
                TownRaidPreparationMemberCardView card = Instantiate(_memberCardPrefab, _memberContainer);
                card.EquipmentHoverStarted += ForwardHoverStarted;
                card.EquipmentHoverEnded += ForwardHoverEnded;
                _cards.Add(card);
            }

            _cards[index].gameObject.SetActive(true);
            _cards[index].Present(members[index]);
        }

        for (int index = members.Count; index < _cards.Count; index++)
        {
            _cards[index].gameObject.SetActive(false);
        }
    }

    private void OnDestroy()
    {
        for (int index = 0; index < _cards.Count; index++)
        {
            if (_cards[index] == null) continue;
            _cards[index].EquipmentHoverStarted -= ForwardHoverStarted;
            _cards[index].EquipmentHoverEnded -= ForwardHoverEnded;
        }
    }

    private void ForwardHoverStarted(TownRaidPreparationEquipmentHover hover) => EquipmentHoverStarted?.Invoke(hover);

    private void ForwardHoverEnded(TownRaidPreparationEquipmentHover hover) => EquipmentHoverEnded?.Invoke(hover);
}
