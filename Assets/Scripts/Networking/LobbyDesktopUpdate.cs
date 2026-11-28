#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.IO;
using Process = System.Diagnostics.Process;
using ProcessStartInfo = System.Diagnostics.ProcessStartInfo;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
#endif

public partial class LobbyUI
{
    private void CheckForDesktopUpdate()
    {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        _updateLauncher = Environment.GetEnvironmentVariable("DICEBOUND_DESKTOP_LAUNCHER");
        if (File.Exists(_updateLauncher))
            StartCoroutine(RunUpdateWorker(false));
        if (Environment.GetEnvironmentVariable("DICEBOUND_UPDATE_RESTART_FAILED") == "1")
            statusText.text = "Не удалось установить обновление. Попробуйте ещё раз.";
#endif
    }

    private void ShowPendingDesktopUpdate()
    {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        if (_desktopUpdateVersion == null || _updateModal != null || _isConnecting || GameplayInputGate.IsModalOpen)
            return;

        var card = AtlasUi.Panel(lobbyPanel.transform, "DesktopUpdate", AtlasUi.Paper);
        _updateCard = card;
        card.anchorMin = card.anchorMax = new Vector2(0.5f, 0.5f);
        card.sizeDelta = new Vector2(640, 290);
        var stripe = AtlasUi.Panel(card, "Accent", AtlasUi.Forest);
        AtlasUi.Place(stripe, 0, 0, 640, 8);
        var title = AtlasUi.Text(card, "Доступно обновление", 36, title: true, height: 60);
        AtlasUi.Place(title.rectTransform, 34, 28, 572, 60);
        _updateVersionLabel = AtlasUi.Text(card, "", 20, AtlasUi.Muted, height: 32);
        AtlasUi.Place(_updateVersionLabel.rectTransform, 34, 93, 572, 32);
        _updateStatus = AtlasUi.Text(card, "", 20, height: 64);
        AtlasUi.Place(_updateStatus.rectTransform, 34, 128, 572, 64);
        _updateLater = AtlasUi.Button(card, "Позже", DismissDesktopUpdate, height: 48);
        AtlasUi.Place((RectTransform)_updateLater.transform, 34, 211, 145, 48);
        _updatePrimary = AtlasUi.Button(card, "Скачать обновление", OnDesktopUpdateClicked, true, height: 48);
        AtlasUi.Place((RectTransform)_updatePrimary.transform, 212, 211, 394, 48);
        _updatePrimaryLabel = _updatePrimary.GetComponentInChildren<Text>();
        _updateModal = UiModalScope.Wrap(card.gameObject, _updatePrimary);
        _updateModal.GetComponent<UiModalScope>().dismiss = DismissDesktopUpdate;
        RefreshDesktopUpdate();
        _updateModal.SetActive(true);
#endif
    }

    private void FitDesktopUpdate(float width, float height)
    {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        if (_updateCard != null)
            _updateCard.localScale = Vector3.one * Mathf.Clamp01(Mathf.Min((width - 32) / 640, (height - 32) / 290));
#endif
    }

    private void StopDesktopUpdateWorker()
    {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        if (_updateWorker != null)
            StopUpdateProcess(_updateWorker);
#endif
    }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    private const int InstallUpdateExitCode = 42;
    private string _updateLauncher;
    private string _desktopUpdateVersion;
    private bool _updateReady;
    private bool _updateBusy;
    private Process _updateWorker;
    private GameObject _updateModal;
    private RectTransform _updateCard;
    private Text _updateStatus;
    private Text _updateVersionLabel;
    private Text _updatePrimaryLabel;
    private Button _updatePrimary;
    private Button _updateLater;

    private void RefreshDesktopUpdate(string message = null)
    {
        if (_updateModal == null) return;
        _updateVersionLabel.text = $"Установлена {Application.version}   ·   Новая версия {_desktopUpdateVersion}";
        _updateStatus.text = message ?? (_updateReady
            ? "Обновление скачано. Dicebound перезапустится для установки."
            : "Скачайте новую версию, чтобы установить её прямо из Dicebound.");
        _updatePrimaryLabel.text = _updateReady ? "Установить и перезапустить" : "Скачать обновление";
        _updatePrimary.interactable = _updateLater.interactable = !_updateBusy;
        if (!_updateBusy && _updateModal.activeInHierarchy)
            EventSystem.current?.SetSelectedGameObject(_updatePrimary.gameObject);
    }

    private void DismissDesktopUpdate()
    {
        if (_updateBusy) return;
        _desktopUpdateVersion = null;
        _updateModal.SetActive(false);
        Destroy(_updateModal);
    }

    private void OnDesktopUpdateClicked()
    {
        if (_updateBusy) return;
        if (_updateReady)
        {
            _updateBusy = true;
            RefreshDesktopUpdate("Перезапускаем Dicebound…");
            PlayerPrefs.Save();
            Application.Quit(InstallUpdateExitCode);
            return;
        }
        StartCoroutine(RunUpdateWorker(true));
    }

    private IEnumerator RunUpdateWorker(bool download)
    {
        var output = new ConcurrentQueue<string>();
        var start = new ProcessStartInfo(_updateLauncher, "--dicebound-update-worker " +
            (download ? "download " + _desktopUpdateVersion : "check"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true
        };
        if (download)
        {
            _updateBusy = true;
            RefreshDesktopUpdate("Подключаемся к серверу обновлений…");
        }
        var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, line) => { if (line.Data != null) output.Enqueue(line.Data); };
        bool started = false;
        try
        {
            started = process.Start();
            if (started) process.BeginOutputReadLine();
        }
        catch (Exception error)
        {
            Debug.LogWarning($"Dicebound updater: {error.Message}");
            if (started) StopUpdateProcess(process);
            started = false;
        }

        string detectedVersion = null;
        bool succeeded = false;
        if (started)
        {
            _updateWorker = process;
            float deadline = Time.realtimeSinceStartup + (download ? 120f : 20f);
            while (true)
            {
                bool exited = process.HasExited;
                if (exited) process.WaitForExit();
                while (output.TryDequeue(out var line))
                {
                    deadline = Time.realtimeSinceStartup + 120f;
                    var parts = line.Split(new[] { ' ' }, 2);
                    if (parts.Length != 2) continue;
                    if (parts[0] == "available" && IsNewDesktopVersion(parts[1]))
                        detectedVersion = parts[1];
                    else if (download && parts[0] == "progress" && int.TryParse(parts[1], out int percent))
                        _updateStatus.text = $"Скачиваем обновление… {Mathf.Clamp(percent, 0, 100)}%";
                    else if (parts[0] == "error")
                        Debug.LogWarning($"Dicebound updater: {parts[1]}");
                }
                if (exited)
                {
                    succeeded = process.ExitCode == 0;
                    break;
                }
                if (Time.realtimeSinceStartup >= deadline)
                {
                    StopUpdateProcess(process);
                    break;
                }
                yield return null;
            }
            _updateWorker = null;
        }
        process.Dispose();

        if (detectedVersion != null)
            _desktopUpdateVersion = detectedVersion;
        if (download)
        {
            _updateBusy = false;
            _updateReady = succeeded;
            RefreshDesktopUpdate(!succeeded && detectedVersion == null
                ? "Не удалось скачать обновление. Проверьте подключение и попробуйте ещё раз." : null);
        }
    }

    private static bool IsNewDesktopVersion(string value) =>
        Version.TryParse(value, out var available) && Version.TryParse(Application.version, out var current)
        && available > current;

    private static void StopUpdateProcess(Process process)
    {
        try { if (!process.HasExited) process.Kill(); }
        catch (InvalidOperationException) { }
    }
#endif
}
