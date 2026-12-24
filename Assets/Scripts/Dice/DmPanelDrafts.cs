using System;
using System.Linq;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

public partial class DmPanelUI
{
    private string[] _referenceDraftBaseline, _statBlockDraftBaseline;
    private string _draftCampaignId, _statBlockSource, _referenceSource;
    private NetworkManager _draftSession;
    private readonly Dictionary<string, (string[] Values, string Source)> _statBlockDrafts = new();
    private readonly Dictionary<string, (string[] Values, string Source)> _referenceDrafts = new();
    private string[] ReferenceDraftValues() => _referenceTitle == null ? Array.Empty<string>() : new[]
    {
        _referenceTitle.text, _referenceCategory.text, _referenceTags.text, _referenceBody.text,
        _referenceMasterOnly.ToString(), _referencePinned.ToString()
    };
    private string[] StatBlockDraftValues() => _statBlockInputs == null ? Array.Empty<string>() :
        _statBlockInputs.Select(input => input.text).Concat(new[] { _statBlockVisibleFieldsDraft.ToString() }).ToArray();
    private bool ReferenceDraftDirty => _referenceDraftBaseline != null && !_referenceDraftBaseline.SequenceEqual(ReferenceDraftValues());
    private bool StatBlockDraftDirty => _statBlockDraftBaseline != null && !_statBlockDraftBaseline.SequenceEqual(StatBlockDraftValues());
    public bool HasUnsavedLibraryDrafts => ReferenceDraftDirty || StatBlockDraftDirty || _referenceDrafts.Count > 0 || _statBlockDrafts.Count > 0;
    private void RememberReferenceDraft()
    {
        _referenceDraftBaseline = ReferenceDraftValues();
        _referenceSource = CurrentReferenceSource();
        _draftCampaignId = SceneFileStore.CampaignId;
    }

    private void RememberStatBlockDraft()
    {
        _statBlockDraftBaseline = StatBlockDraftValues();
        _statBlockSource = CurrentStatBlockSource();
        _draftCampaignId = SceneFileStore.CampaignId;
    }

    private string CurrentReferenceSource()
    {
        var entry = Array.Find(SceneFileStore.GetReferenceEntries(), item => item.id == _selectedReferenceId);
        return entry == null ? null : JsonUtility.ToJson(entry);
    }

    private string CurrentStatBlockSource()
    {
        var block = Array.Find(SceneFileStore.GetStatBlocks(), item => item.id == _selectedStatBlockId);
        return block == null ? null : JsonUtility.ToJson(block);
    }

    private void RememberBeforeSwitch(bool reference)
    {
        if (reference && ReferenceDraftDirty)
            _referenceDrafts[_selectedReferenceId ?? ""] = (ReferenceDraftValues(), _referenceSource);
        if (!reference && StatBlockDraftDirty)
            _statBlockDrafts[_selectedStatBlockId ?? ""] = (StatBlockDraftValues(), _statBlockSource);
    }

    private void RestoreLibraryDraft(bool reference)
    {
        if (reference)
        {
            if (!_referenceDrafts.Remove(_selectedReferenceId ?? "", out var draft)) return;
            _referenceTitle.SetTextWithoutNotify(draft.Values[0]);
            _referenceCategory.SetTextWithoutNotify(draft.Values[1]);
            _referenceTags.SetTextWithoutNotify(draft.Values[2]);
            _referenceBody.SetTextWithoutNotify(draft.Values[3]);
            _referenceMasterOnly = bool.Parse(draft.Values[4]);
            _referencePinned = bool.Parse(draft.Values[5]);
            UpdateReferenceToggles();
            _referenceSource = draft.Source;
            _referenceHint.text = _referenceSource == CurrentReferenceSource()
                ? "Восстановлены несохранённые правки." : "Запись изменилась. Перечитайте её, прежде чем сохранять.";
        }
        else
        {
            if (!_statBlockDrafts.Remove(_selectedStatBlockId ?? "", out var draft)) return;
            for (int i = 0; i < _statBlockInputs.Length; i++) _statBlockInputs[i].SetTextWithoutNotify(draft.Values[i]);
            _statBlockVisibleFieldsDraft = int.Parse(draft.Values[^1]);
            UpdateStatBlockVisibilityLabels();
            SyncAtlasAbilities();
            _statBlockSource = draft.Source;
            _statBlockHint.text = _statBlockSource == CurrentStatBlockSource()
                ? "Восстановлены несохранённые правки." : "Статблок изменился. Перечитайте его, прежде чем сохранять.";
        }
    }

    private void GuardLibraryDraft(bool reference, Action action)
    {
        bool dirty = reference ? ReferenceDraftDirty : StatBlockDraftDirty;
        if (!dirty) { action(); return; }
        DiceUI.Instance?.ConfirmAction("Отбросить несохранённые правки?",
            "Текст в редакторе " + (reference ? "справочника" : "статблоков") + " изменён. Вернитесь и сохраните его либо подтвердите переход с потерей этих правок.", action);
    }
    private void RequestNewReference()
    {
        if (_selectedReferenceId == null) return;
        RememberBeforeSwitch(true);
        ClearReferenceInputs();
        RestoreLibraryDraft(true);
    }

    private void RequestNewStatBlock()
    {
        if (_selectedStatBlockId == null) return;
        RememberBeforeSwitch(false);
        ClearStatBlockInputs();
        RestoreLibraryDraft(false);
    }
    private void RequestReferenceImport() => GuardLibraryDraft(true, SceneFileStore.ImportReferenceLibraryDialog);
    private void ReloadSelectedStatBlock() => GuardLibraryDraft(false, () =>
    {
        var block = Array.Find(SceneFileStore.GetStatBlocks(), item => item.id == _selectedStatBlockId);
        if (block == null) ClearStatBlockInputs(); else SelectStatBlockCore(block);
    });
    private void SelectReference(ReferenceEntry entry)
    {
        if (entry == null) return;
        if (entry.id == _selectedReferenceId)
        {
            if (ReferenceDraftDirty) GuardLibraryDraft(true, () => SelectReferenceCore(entry));
            return;
        }
        RememberBeforeSwitch(true);
        SelectReferenceCore(entry);
        RestoreLibraryDraft(true);
    }
    private void SelectStatBlock(StatBlockDefinition block)
    {
        if (block == null || block.id == _selectedStatBlockId) return;
        RememberBeforeSwitch(false);
        SelectStatBlockCore(block);
        RestoreLibraryDraft(false);
    }
    private void WatchLibraryDrafts()
    {
        foreach (var input in _statBlockInputs)
            input.onValueChanged.AddListener(_ => { if (StatBlockDraftDirty) _statBlockHint.text = "Есть несохранённые правки. Сохраните статблок перед выбором другого."; });
        foreach (var input in new[] { _referenceTitle, _referenceCategory, _referenceTags, _referenceBody })
            input.onValueChanged.AddListener(_ => { if (ReferenceDraftDirty) _referenceHint.text = "Есть несохранённые правки. Сохраните запись перед выбором другой."; });
    }
    public void ResetLibraryDraftsAfterLoad()
    {
        _referenceDrafts.Clear();
        _statBlockDrafts.Clear();
        ClearReferenceInputs(); ClearStatBlockInputs();
        _referenceSignature = _statBlockSignature = null;
    }
    public void ResetReferenceDraftAfterImport()
    {
        _referenceDrafts.Clear();
        ClearReferenceInputs();
        _referenceSignature = null;
    }
    private void RefreshDraftContext()
    {
        string campaign = SceneFileStore.CampaignId;
        var session = NetworkManager.Singleton?.IsHost == true ? NetworkManager.Singleton : null;
        if (_draftSession != session || _draftCampaignId != campaign) ResetLibraryDraftsAfterLoad();
        _draftCampaignId = campaign;
        _draftSession = session;
    }
}
