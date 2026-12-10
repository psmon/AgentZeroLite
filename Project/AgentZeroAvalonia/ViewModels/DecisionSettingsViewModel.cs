using System.Collections.ObjectModel;
using Agent.Common;
using Agent.Common.Decisions;
using Agent.Common.Llm;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AgentZeroAvalonia.ViewModels;

/// <summary>One on-device decision model in the picker, with its download state.</summary>
public sealed partial class LocalDecisionModelItem(LocalDecisionModel model) : ObservableObject
{
    public LocalDecisionModel Model { get; } = model;
    public string Name => Model.DisplayName;
    public string Notes => $"{Model.Licence} · T={Model.Temperature:0.###} · {Model.Notes}";
    [ObservableProperty] private bool _installed = LocalDecisionModelCatalog.IsAvailable(model);
    public override string ToString() => Name;
}

/// <summary>
/// Settings → Decision AI (<c>decision-settings.json</c>, ZeroCommon <see cref="DecisionSettingsStore"/>): which
/// engine answers judgement questions — TypeSafe's hosted Jev or an open-weight model on this machine — its key
/// (sealed at rest, importable from agent-one) and a Test / Try question to prove it. Kept off the LLM page:
/// the chat model talks, this one judges.
/// </summary>
public partial class DecisionSettingsViewModel : ObservableObject
{
    public DecisionSettingsViewModel()
    {
        foreach (var m in LocalDecisionModelCatalog.All) LocalModels.Add(new LocalDecisionModelItem(m));
        Load();
    }

    public ObservableCollection<LocalDecisionModelItem> LocalModels { get; } = [];

    [ObservableProperty] private bool _useOff;
    [ObservableProperty] private bool _useJev;
    [ObservableProperty] private bool _useLocal;
    [ObservableProperty] private string _jevBaseUrl = "";
    [ObservableProperty] private string _jevModel = "";
    [ObservableProperty] private string _jevApiKey = "";
    [ObservableProperty] private string _keySource = "";
    [ObservableProperty] private decimal? _floor;
    [ObservableProperty] private LocalDecisionModelItem? _selectedLocalModel;
    [ObservableProperty] private bool _localGpu = true;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private int _downloadPercent;
    [ObservableProperty] private bool _downloading;

    [ObservableProperty] private string _tryState = "사용자 요청: 오늘 서울 날씨 어때?";
    [ObservableProperty] private string _tryQuestion = "Which kind of tool does the agent need to answer this request?";
    [ObservableProperty] private string _tryOptions = "web=Needs fresh information from the internet; files=Needs files on this computer; answer=Can be answered directly";
    [ObservableProperty] private string _tryResult = "";

    private CancellationTokenSource? _downloadCts;

    public bool LocalSupported => OperatingSystem.IsWindows();

    public void Load()
    {
        var s = DecisionSettingsStore.Load();
        UseOff = s.Engine == DecisionEngineKinds.Off;
        UseJev = s.Engine == DecisionEngineKinds.Jev;
        UseLocal = s.Engine == DecisionEngineKinds.Local;
        JevBaseUrl = s.JevBaseUrl;
        JevModel = s.JevModel;
        JevApiKey = s.JevApiKey;
        Floor = (decimal)s.ResolveFloor();
        LocalGpu = s.LocalDevice != "cpu";
        SelectedLocalModel = LocalModels.FirstOrDefault(m => m.Model.Id == LocalDecisionModelCatalog.FindById(s.LocalModelId).Id);
        RefreshKeySource(s);
    }

    private void RefreshKeySource(DecisionSettings s)
    {
        var (key, source) = DecisionSettingsStore.ResolveJevKey(s);
        KeySource = key.Length == 0 ? "No key yet — paste one, or import agent-one's." : $"Key {DecisionSettingsStore.Mask(key)} from {source}.";
    }

    public DecisionSettings Build()
    {
        var s = DecisionSettingsStore.Load(); // keep fields this page does not show (timeouts, context)
        s.Engine = UseJev ? DecisionEngineKinds.Jev : UseLocal ? DecisionEngineKinds.Local : DecisionEngineKinds.Off;
        s.JevBaseUrl = string.IsNullOrWhiteSpace(JevBaseUrl) ? new DecisionSettings().JevBaseUrl : JevBaseUrl.Trim().TrimEnd('/');
        s.JevModel = string.IsNullOrWhiteSpace(JevModel) ? "jev-latest" : JevModel.Trim();
        s.JevApiKey = JevApiKey?.Trim() ?? "";
        s.ConfidenceFloor = Math.Clamp((double)(Floor ?? 0.6m), 0, 1);
        s.LocalModelId = SelectedLocalModel?.Model.Id ?? LocalDecisionModelCatalog.Default.Id;
        s.LocalDevice = LocalGpu ? "auto" : "cpu";
        return s;
    }

    [RelayCommand]
    private void Save()
    {
        try
        {
            var s = Build();
            DecisionSettingsStore.Save(s);
            RefreshKeySource(s);
            Status = s.Engine == DecisionEngineKinds.Off ? "Saved — judgement is off." : $"Saved — {s.Engine} answers judgement questions.";
            AppLogger.Log($"[Settings] decision saved | engine={s.Engine} jevModel={s.JevModel} local={s.LocalModelId}/{s.LocalDevice} floor={s.ConfidenceFloor:0.00}");
        }
        catch (Exception ex)
        {
            Status = "Save failed: " + ex.Message;
        }
    }

    [RelayCommand]
    private void ImportAgentOneKey()
    {
        var key = AgentOneCredentials.TryReadJevKey(null, out var why);
        if (key is null)
        {
            Status = why;
            return;
        }
        JevApiKey = key;
        if (UseOff) { UseOff = false; UseJev = true; }
        Save();
        Status = $"Imported agent-one's Jev key ({DecisionSettingsStore.Mask(key)}) and saved it sealed.";
    }

    [RelayCommand]
    private async Task TestAsync()
    {
        var s = Build();
        var engine = DecisionEngines.Create(s);
        if (engine is null)
        {
            Status = "Judgement is off — choose Jev or On-device first.";
            return;
        }
        Busy = true;
        Status = UseLocal ? "Testing — the first local call loads the model (a few seconds)…" : "Testing…";
        try
        {
            var check = await Task.Run(() => engine.CheckAsync(CancellationToken.None));
            Status = $"{engine.Name}: {check.Message}";
        }
        finally
        {
            (engine as IDisposable)?.Dispose();
            Busy = false;
        }
    }

    [RelayCommand]
    private async Task TryAsync()
    {
        var engine = DecisionEngines.Create(Build());
        if (engine is null)
        {
            TryResult = "Judgement is off.";
            return;
        }
        var options = (TryOptions ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Split('=', 2) is var kv && kv.Length == 2 ? new DecisionOption(kv[0].Trim(), kv[1].Trim()) : new DecisionOption(p, p))
            .ToArray();
        Busy = true;
        try
        {
            var d = await Task.Run(() => engine.ChooseAsync(TryState ?? "", TryQuestion ?? "", options, CancellationToken.None));
            TryResult = d.Ok
                ? $"→ {d.Choice}  (confidence {d.Confidence:0.00}{(d.Clears(Build().ResolveFloor()) ? "" : " — below the floor, a person would be asked")})\n" +
                  string.Join("   ", d.Ranked.Select(p => $"{p.Key} {p.Value:0.00}")) + $"\n{d.Message}"
                : "✗ " + d.Message;
        }
        finally
        {
            (engine as IDisposable)?.Dispose();
            Busy = false;
        }
    }

    [RelayCommand]
    private async Task DownloadAsync()
    {
        var item = SelectedLocalModel;
        if (item is null || item.Installed || Downloading) return;
        _downloadCts = new CancellationTokenSource();
        Downloading = true;
        Status = $"Downloading {item.Model.DisplayName}…";
        try
        {
            var progress = new Progress<DownloadProgress>(p =>
            {
                if (p.TotalBytes > 0) DownloadPercent = (int)(p.BytesReceived * 100 / p.TotalBytes);
                Status = $"Downloading {item.Model.Id} — {p.BytesReceived / 1048576} / {p.TotalBytes / 1048576} MB, {p.BytesPerSecond / 1048576:0.0} MB/s";
            });
            await LlmModelDownloader.DownloadAsync(item.Model.DownloadUrl, LocalDecisionModelCatalog.PathFor(item.Model), progress, _downloadCts.Token);
            item.Installed = LocalDecisionModelCatalog.IsAvailable(item.Model);
            Status = item.Installed ? $"{item.Model.Id} is ready." : "Download finished but the file looks incomplete.";
        }
        catch (OperationCanceledException)
        {
            Status = "Download cancelled — it resumes where it stopped.";
        }
        catch (Exception ex)
        {
            Status = "Download failed: " + ex.Message;
        }
        finally
        {
            Downloading = false;
            _downloadCts = null;
        }
    }

    [RelayCommand]
    private void CancelDownload() => _downloadCts?.Cancel();

    partial void OnSelectedLocalModelChanged(LocalDecisionModelItem? value)
    {
        if (value is not null) value.Installed = LocalDecisionModelCatalog.IsAvailable(value.Model);
        OnPropertyChanged(nameof(SelectedNotes));
        OnPropertyChanged(nameof(CanDownload));
    }

    public string SelectedNotes => SelectedLocalModel is { } m
        ? $"{m.Notes}\n{(m.Installed ? "Installed: " : "Not downloaded — will go to ")}{LocalDecisionModelCatalog.PathFor(m.Model)}"
        : "";

    public bool CanDownload => SelectedLocalModel is { Installed: false };

    partial void OnDownloadingChanged(bool value) => OnPropertyChanged(nameof(CanDownload));

    partial void OnStatusChanged(string value)
    {
        // A download finishing changes Installed; keep the notes line honest without a re-select.
        Dispatcher.UIThread.Post(() =>
        {
            OnPropertyChanged(nameof(SelectedNotes));
            OnPropertyChanged(nameof(CanDownload));
        });
    }
}
