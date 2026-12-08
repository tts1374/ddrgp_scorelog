using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;

namespace JacketCatalogCollector;

public sealed partial class MainViewModel
{
    private readonly AiReviewSuggestions? aiReviewSuggestions;
    private readonly bool hasGeminiApiKey =
        AiReviewSuggestions.HasApiKey(Environment.GetEnvironmentVariable("GEMINI_API_KEY"));
    private Dictionary<string, AiReviewSuggestion> suggestions = new(StringComparer.Ordinal);
    private bool projectionIsStale;
    private bool projectionWriteConfirmed;
    private string? projectionStaleReason;
    private bool collectionStarting;
    private bool collectionStopping;

    public ObservableCollection<AiReviewGateRow> AiGateRows { get; } = [];
    public ObservableCollection<ManualReviewDraftRow> AiTriageRows { get; } = [];
    public string AiReviewNotice { get; private set; } = "";
    public string AiKeyNotice => hasGeminiApiKey ? ""
        : "AI 取得停止中。GEMINI_API_KEY を起動環境に設定してアプリを再起動してください。";
    public bool CanEvaluateAiReview => CanUseManualReviewActions && hasGeminiApiKey
        && aiReviewSuggestions is not null && ManualReviewRows.Count > 0;
    public bool CanApplyAiGateRows => CanUseManualReviewActions && AiGateRows.Any(row => row.IsSelected);
    public int SelectedAiGateCount => AiGateRows.Count(row => row.IsSelected);
    public bool IsGeminiKeyMissing => !hasGeminiApiKey;
    public bool HasAiReviewNotice => AiReviewNotice.Length > 0;

    public bool CanStartExclusiveOperation => !IsBusy
        && !collectionStarting
        && !collectionStopping
        && WindowCapture?.IsDetecting != true
        && WindowCapture?.Lifecycle.State is not (CaptureLifecycleState.Starting
            or CaptureLifecycleState.Capturing or CaptureLifecycleState.Stopping)
        && Observation?.IsActive != true;
    public bool CanChangeCollectorData => CanStartExclusiveOperation && !projectionIsStale;
    public bool CanReloadAfterWrite => CanStartExclusiveOperation && projectionIsStale;
    public bool CanCancelMaster => IsBusy && OperationState == CollectorOperationState.UpdatingMaster;
    public bool CanStartSelectedCollection => CanStartCollection && WindowCapture?.SelectedCandidate is not null;
    public bool CanSaveCapturedObservation => !collectionStarting && !collectionStopping && !IsBusy
        && Observation?.CanAdopt == true;
    public bool CanConfigureCollectionAutoSave => !collectionStarting && !collectionStopping && !IsBusy
        && Observation?.CanConfigureAutoSave == true;
    public IEnumerable<ProjectionSong> UncollectedSongs => projection?.Songs
        .Where(song => song.CoverageStatus == "uncollected") ?? [];
    public string ProjectionFreshnessDisplay => !projectionIsStale ? ""
        : projectionStaleReason ?? (projectionWriteConfirmed ? "保存済み・状態の再取得に失敗。表示は更新前の状態です。"
            : "状態の再取得に失敗。表示は更新前の状態です。");

    internal void BeginDiagnostics(string title)
    {
        if (!CanChangeCollectorData)
        {
            throw new InvalidOperationException("別の処理を実行中です。");
        }
        IsBusy = true;
        StatusTitle = title;
        StatusMessage = "";
    }

    internal void EndDiagnostics(string title, string message)
    {
        StatusTitle = title;
        StatusMessage = message;
        IsBusy = false;
    }

    private void MarkProjectionStale(bool writeConfirmed = true, string? reason = null)
    {
        projectionIsStale = true;
        projectionWriteConfirmed = writeConfirmed;
        projectionStaleReason = reason;
        NotifyOperationDisplayProperties();
    }

    internal void SetCollectionStarting(bool value)
    {
        collectionStarting = value;
        if (value)
        {
            collectionTargetCount = CountCoverage("uncollected");
            collectionEndResult = "—";
            OnPropertyChanged(nameof(CollectionEndResultDisplay));
            StatusTitle = "収集を開始中";
            StatusMessage = "選択した DDR GP ウィンドウに接続しています。";
        }
        else if (OperationState == CollectorOperationState.Collecting)
        {
            StatusTitle = "ジャケット収集中";
            StatusMessage = "停止すると保存した観測を照合します。";
        }
        else if (StatusTitle == "収集を開始中")
        {
            StatusTitle = "収集停止";
            StatusMessage = "DDR GP の接続状態を確認してください。";
        }
        NotifyOperationDisplayProperties();
    }

    internal void SetCollectionStopping(bool value)
    {
        collectionStopping = value;
        NotifyOperationDisplayProperties();
    }

    private void LoadAiSuggestions()
    {
        try
        {
            var document = projection is null ? null : aiReviewSuggestions?.Load(projection);
            SetAiSuggestions(document);
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            SetAiSuggestions(null, "AI 補助 JSON を読み込めません。形式、入力世代、またはファイルの状態を確認してください。");
        }
    }

    private void SetAiSuggestions(AiReviewDocument? document, string notice = "")
    {
        suggestions = document?.Rows.ToDictionary(row => row.ObservationId, StringComparer.Ordinal)
            ?? new Dictionary<string, AiReviewSuggestion>(StringComparer.Ordinal);
        AiGateRows.Clear();
        AiReviewNotice = notice;
        OnPropertyChanged(nameof(AiReviewNotice));
        OnPropertyChanged(nameof(HasAiReviewNotice));
        RebuildAiLanes();
    }

    private void RebuildAiLanes()
    {
        if (projection is null)
        {
            AiGateRows.Clear();
            AiTriageRows.Clear();
            NotifyAiGateSelection();
            return;
        }
        var songs = projection.Songs.ToDictionary(song => song.SongId, StringComparer.Ordinal);
        var existing = AiGateRows.ToDictionary(row => row.Draft);
        AiGateRows.Clear();
        AiTriageRows.Clear();
        foreach (var draft in ManualReviewRows)
        {
            var pool = AiReviewSuggestions.CandidateIds(draft.Reference, songs).ToArray();
            var candidate = suggestions.GetValueOrDefault(draft.ObservationId);
            if (candidate is not null && (candidate.ReferenceId != draft.ReferenceId
                || candidate.Revision != draft.Reference.Revision
                || candidate.Choice.Any(option => option.OptionId != AiReviewSuggestion.None
                    && !pool.Contains(option.OptionId, StringComparer.Ordinal))))
            {
                candidate = null;
            }
            if (candidate?.PassesGate == true && !draft.ShouldPersistDraft)
            {
                AiGateRows.Add(existing.GetValueOrDefault(draft) ?? new AiReviewGateRow(
                    draft, songs[candidate.Choice[0].OptionId], projection.Songs,
                    candidate.Choice[0].Probability, candidate.Margin!.Value, candidate.Noul!.Value,
                    NotifyAiGateSelection));
                continue;
            }

            var ranked = candidate?.Choice.Where(option => option.OptionId != AiReviewSuggestion.None)
                .Select(option => new AiReviewCandidate(songs[option.OptionId], option.Probability))
                .ToArray() ?? [];
            draft.SetAiReviewDetails(
                ranked.Length > 0 ? ranked : pool.Take(2).Select(id => new AiReviewCandidate(songs[id], null)).ToArray(),
                candidate?.Reason switch
                {
                    "threshold_not_met" => "しきい値未達",
                    "none_of_the_above" => "一致候補なし",
                    "input_unverified" => "入力画像の検証不可",
                    "no_candidates" => "照合候補なし",
                    "api_error" => "AI リクエスト失敗",
                    "invalid_response" => "AI 応答が不正",
                    _ => "AI 未評価",
                });
            AiTriageRows.Add(draft);
        }
        if (SelectedManualReviewRow is null || !AiTriageRows.Contains(SelectedManualReviewRow))
        {
            SelectedManualReviewRow = AiTriageRows.FirstOrDefault();
        }
        NotifyAiGateSelection();
    }

    private void NotifyAiGateSelection()
    {
        OnPropertyChanged(nameof(CanApplyAiGateRows));
        OnPropertyChanged(nameof(SelectedAiGateCount));
    }

    public async Task EvaluateAiReviewAsync(CancellationToken token = default)
    {
        if (!CanEvaluateAiReview || projection is null || aiReviewSuggestions is null)
        {
            return;
        }
        IsBusy = true;
        StatusTitle = "AI 候補を取得中";
        StatusMessage = "未レビュー観測を評価しています。";
        try
        {
            var document = await aiReviewSuggestions.EvaluateAsync(projection, fixedDatabasePaths, token);
            var failures = document.Rows.Count(row => row.Status == "error");
            SetAiSuggestions(document, failures == 0 ? "" : $"AI 評価エラー {failures} 件。目視で確認できます。");
            StatusTitle = "AI 候補の取得完了";
            StatusMessage = $"レーン A {AiGateRows.Count} 件 / レーン B {AiTriageRows.Count} 件";
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            StatusTitle = "AI 候補の取得失敗";
            StatusMessage = "補助候補を更新できませんでした。手動レビューは利用できます。";
        }
        finally
        {
            IsBusy = false;
        }
    }

    internal Task<bool> ApplyAiGateRowsAsync(
        IReadOnlyList<AiReviewGateRow> selected, CancellationToken token)
    {
        if (!CanUseManualReviewActions || selected.Count == 0
            || selected.Any(row => !AiGateRows.Contains(row) || !row.IsSelected
                || row.Draft.ShouldPersistDraft || !row.Songs.Contains(row.Song)))
        {
            return Task.FromResult(false);
        }
        var ids = selected.Select(row => row.Draft.ObservationId).ToHashSet(StringComparer.Ordinal);
        foreach (var row in selected)
        {
            row.Draft.TruthSongId = row.Song.SongId;
        }
        return ApplyDraftsAsync(token, ids);
    }
}
