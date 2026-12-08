using System.ComponentModel;

namespace JacketCatalogCollector;

public sealed class NearJacketSide(ProjectionSong song, ReviewReference reference, string status)
    : INotifyPropertyChanged
{
    public ProjectionSong Song { get; } = song;
    public string? SourceImagePath { get; } = reference.SourceImagePath;
    public string Status { get; } = status;
    public string ArtistDetail => string.IsNullOrWhiteSpace(Song.Artist)
        ? "M7 result-text feature" : $"{Song.Artist} · M7 result-text feature";
    public bool IsSelected { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void UpdateSelection(string? songId)
    {
        IsSelected = Song.SongId == songId;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
    }
}

public sealed record NearJacketCard(NearJacketPair Pair, NearJacketSide Left, NearJacketSide Right)
{
    public string CommonCharts => string.Join(" · ",
        Pair.Charts.Select(chart => $"{chart.PlayStyle} / {chart.Difficulty} / Lv{chart.Level}"));
}

public sealed partial class MainViewModel
{
    private readonly IResultTextService? resultTextService;
    private IReadOnlyList<NearJacketCard> nearJackets = [];
    private NearJacketSide? selectedResultSong;
    private string nearPairFilter = "all";
    private string libraryResultTextFilter = "all";
    private bool isResultPngMode;
    private ResultTextPreview? resultPreview;
    private ResultInput? resultInput;
    private string resultNotice = "";
    private bool resultNoticeIsError;

    public IReadOnlyList<CoverageStatusOption> NearPairFilters { get; } =
        [new("all", "すべてのペア"), new("missing", "欠落ありのみ")];
    public IReadOnlyList<CoverageStatusOption> LibraryResultTextFilters { get; } =
        [new("all", "すべての M7 状態"), new("complete", "complete"), new("missing", "M7 欠落あり")];

    public string LibraryResultTextFilter
    {
        get => libraryResultTextFilter;
        set
        {
            if (SetField(ref libraryResultTextFilter, value))
                ApplyFilters();
        }
    }

    public string NearPairFilter
    {
        get => nearPairFilter;
        set
        {
            if (CanChangeCollectorData && SetField(ref nearPairFilter, value))
                NotifyNearPairs();
        }
    }

    public IReadOnlyList<NearJacketCard> VisibleNearPairs => NearPairFilter == "missing"
        ? nearJackets.Where(item => item.Pair.CollectionRequired).ToArray() : nearJackets;
    public string NearPairEmptyMessage => VisibleNearPairs.Count > 0 ? ""
        : projection is null ? "曲情報とカタログを読み込むと近似ペアを表示します。"
        : projection.NearJackets.Status == "unavailable" ? NearInventoryReason
        : NearPairFilter == "missing" ? "欠落のあるペアはありません。" : "近似ペアはありません。";
    public string NearMissingDisplay => projection?.ReleaseReadiness.NearM7Missing.Count is { } count
        ? count.ToString("N0") : projection is null ? "—" : "利用不能";
    public string NearRailDisplay => projection?.ReleaseReadiness.NearM7Missing.Count is { } count
        ? $"{count:N0} 曲" : NearMissingDisplay;
    public string NearMissingChip => projection?.ReleaseReadiness.NearM7Missing.Count is { } count
        ? $"欠落 {count:N0} 曲" : NearMissingDisplay;
    public bool NearHasMissing => projection?.ReleaseReadiness.NearM7Missing.Count is > 0;
    public bool NearInventoryAvailable => projection?.NearJackets.Status == "available";
    public string NearInventoryReason => projection?.NearJackets.Reason switch
    {
        "unsupported_confirmed_extractor" => "確定ジャケットに非対応の extractor があります。",
        "invalid_confirmed_feature" => "確定ジャケットの feature を読み取れません。",
        _ => "曲",
    };
    public NearJacketSide? SelectedResultSong => selectedResultSong;
    public bool IsResultPngMode => isResultPngMode;
    public bool IsResultLiveMode => !isResultPngMode;
    public bool CanAdjustResult => CanChangeCollectorData;
    public bool CanAcquireResult => CanAdjustResult && selectedResultSong is not null && resultTextService is not null;
    public bool CanRegisterResult => CanAcquireResult && resultInput is not null;
    public bool CanStopResult => OperationState == CollectorOperationState.AcquiringResult;
    public bool HasLiveResult => resultInput?.Live == true;
    public bool HasResultPreview => ResultPreview is not null;
    public string ResultRoiVersion => PythonResultTextService.RoiVersion;

    public ResultTextPreview? ResultPreview
    {
        get => resultPreview;
        private set
        {
            if (SetField(ref resultPreview, value))
                OnPropertyChanged(nameof(HasResultPreview));
        }
    }

    public string ResultNotice
    {
        get => resultNotice;
        private set => SetField(ref resultNotice, value);
    }

    public bool ResultNoticeIsError
    {
        get => resultNoticeIsError;
        private set => SetField(ref resultNoticeIsError, value);
    }

    public void SelectResultSong(NearJacketSide side)
    {
        if (!CanAdjustResult || selectedResultSong?.Song.SongId == side.Song.SongId
            || !nearJackets.Any(item => item.Left == side || item.Right == side))
        {
            return;
        }
        ClearResultInput();
        SetSelectedResultSong(side);
    }

    public void SetResultMode(bool png)
    {
        if (!CanAdjustResult || isResultPngMode == png)
            return;
        ClearResultInput();
        isResultPngMode = png;
        OnPropertyChanged(nameof(IsResultPngMode));
        OnPropertyChanged(nameof(IsResultLiveMode));
    }

    public void ClearResultInput(string notice = "", bool error = false)
    {
        resultInput = null;
        ResultPreview = null;
        ResultNoticeIsError = error;
        ResultNotice = notice;
        NotifyResultControls();
    }

    public async Task AcquireResultAsync(
        Func<CancellationToken, Task<byte[]>> readPng, bool live, CancellationToken cancellationToken)
    {
        if (!CanAcquireResult || live != IsResultLiveMode || projection is null)
            return;
        var songId = selectedResultSong!.Song.SongId;
        var identity = projection.Master;
        ClearResultInput();
        IsBusy = true;
        OperationState = CollectorOperationState.AcquiringResult;
        StatusTitle = "RESULT を確認中";
        try
        {
            var png = await readPng(cancellationToken);
            var preview = await resultTextService!.PreviewAsync(png, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            resultInput = new ResultInput(png, live, songId, identity);
            ResultPreview = preview;
            ResultNotice = "RESULT の曲名・アーティストが選択曲と一致することを確認してください。";
            StatusTitle = "RESULT 確認完了";
        }
        catch (OperationCanceledException)
        {
            ClearResultInput("RESULT の取得を取り消しました。");
            StatusTitle = "RESULT 取得取消";
        }
        catch (Exception exception)
        {
            ClearResultInput(exception.Message, error: true);
            StatusTitle = "RESULT 取得失敗";
        }
        finally
        {
            StatusMessage = ResultNotice;
            OperationState = CollectorOperationState.Ready;
            IsBusy = false;
        }
    }

    public async Task RegisterResultAsync()
    {
        if (!CanRegisterResult || resultInput is not { } input)
            return;
        IsBusy = true;
        OperationState = CollectorOperationState.RegisteringResultText;
        InvalidateReleaseVerification();
        StatusTitle = "M7 result-text feature を登録中";
        string? receiptDisplay = null;
        try
        {
            var receipt = await resultTextService!.RegisterAsync(
                input.Png, input.SongId, input.Master, input.Live, CancellationToken.None);
            receiptDisplay = $"新規 {receipt.Inserted:N0} 件 · 重複 {receipt.Duplicate:N0} 件";
            ClearResultInput(receiptDisplay);
            OperationState = CollectorOperationState.ReloadingProjection;
            await LoadProjectionCoreAsync(fixedDatabasePaths.MasterPath, fixedDatabasePaths.CatalogPath,
                CancellationToken.None, registeredResultSongId: input.SongId);
            ResultNotice = $"{receiptDisplay}。近似 M7 欠落 {NearRailDisplay}。";
            StatusTitle = "M7 登録完了";
            OperationState = CollectorOperationState.Ready;
        }
        catch (Exception exception)
        {
            if (receiptDisplay is not null)
                MarkProjectionStale();
            ClearResultInput(receiptDisplay is null ? exception.Message
                : $"{receiptDisplay}。状態の再取得に失敗しました。{exception.Message}", error: true);
            StatusTitle = receiptDisplay is null ? "M7 登録失敗" : "M7 登録済み・状態の再取得に失敗";
            OperationState = CollectorOperationState.Failed;
        }
        finally
        {
            StatusMessage = ResultNotice;
            IsBusy = false;
        }
    }

    private void RefreshNearJackets()
    {
        var selectedId = selectedResultSong?.Song.SongId;
        if (resultInput is not null)
            ClearResultInput();
        if (projection is { } current)
        {
            var songs = current.Songs.ToDictionary(song => song.SongId, StringComparer.Ordinal);
            var references = current.ReviewReferences.ToDictionary(item => item.ReferenceId, StringComparer.Ordinal);
            nearJackets = current.NearJackets.Pairs.Select(pair => new NearJacketCard(pair,
                new NearJacketSide(songs[pair.SongIdA], references[pair.ReferenceIdA], pair.FeatureStatusA),
                new NearJacketSide(songs[pair.SongIdB], references[pair.ReferenceIdB], pair.FeatureStatusB))).ToArray();
        }
        else
        {
            nearJackets = [];
        }
        SetSelectedResultSong(nearJackets.SelectMany(item => new[] { item.Left, item.Right })
            .FirstOrDefault(side => side.Song.SongId == selectedId));
        NotifyNearPairs();
        OnPropertyChanged(nameof(NearMissingDisplay));
        OnPropertyChanged(nameof(NearRailDisplay));
        OnPropertyChanged(nameof(NearMissingChip));
        OnPropertyChanged(nameof(NearHasMissing));
        OnPropertyChanged(nameof(NearInventoryAvailable));
        OnPropertyChanged(nameof(NearInventoryReason));
    }

    private void SetSelectedResultSong(NearJacketSide? side)
    {
        selectedResultSong = side;
        foreach (var card in nearJackets)
        {
            card.Left.UpdateSelection(side?.Song.SongId);
            card.Right.UpdateSelection(side?.Song.SongId);
        }
        OnPropertyChanged(nameof(SelectedResultSong));
        NotifyResultControls();
    }

    private void NotifyNearPairs()
    {
        OnPropertyChanged(nameof(VisibleNearPairs));
        OnPropertyChanged(nameof(NearPairEmptyMessage));
    }

    private void NotifyResultControls()
    {
        OnPropertyChanged(nameof(CanAdjustResult));
        OnPropertyChanged(nameof(CanAcquireResult));
        OnPropertyChanged(nameof(CanRegisterResult));
        OnPropertyChanged(nameof(CanStopResult));
    }

    private sealed record ResultInput(byte[] Png, bool Live, string SongId, ProjectionMaster Master);
}
