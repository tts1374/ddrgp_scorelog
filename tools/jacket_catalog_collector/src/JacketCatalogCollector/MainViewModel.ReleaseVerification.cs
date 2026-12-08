using System.Collections.ObjectModel;

namespace JacketCatalogCollector;

public sealed record ReleaseMetric(string Title, string Value, string Tone, string Note = "",
    string Link = "", int TabIndex = -1);

public sealed partial class MainViewModel
{
    private readonly ReleaseVerificationService releaseVerificationService;
    private readonly ObservableCollection<ReleaseStageResult> releaseStages =
        new(ReleaseVerificationService.WaitingStages());
    private bool checkingReleaseInputs;
    private string? releaseCandidate;
    private string? releaseMasterVersion;
    private bool releaseCandidateBound;
    private string releaseNotice = "";

    public ReleaseVerificationState ReleaseState { get; private set; }
    public ReadOnlyObservableCollection<ReleaseStageResult> ReleaseStages { get; }
    public bool CanVerifyRelease => CanChangeCollectorData && !checkingReleaseInputs && ReleaseInputsReady;
    public string ReleaseSourcePath => releaseVerificationService.DisplayPath(fixedDatabasePaths.CatalogPath);
    public string ReleaseCandidatePath => releaseVerificationService.DisplayPath(
        releaseCandidate ?? releaseVerificationService.SelectCandidatePath());
    public string ReleaseCandidateLabel => ReleaseState == ReleaseVerificationState.Passed
        ? "候補（検証済み）" : releaseCandidateBound ? "候補（未検証）" : "候補";
    public string? ReleaseMasterVersion => ReleaseState == ReleaseVerificationState.Passed
        ? releaseMasterVersion : null;
    public bool HasReleaseMasterVersion => ReleaseMasterVersion is not null;
    public string ReleaseNotice => releaseNotice;
    public bool HasReleaseNotice => releaseNotice.Length != 0;

    public string ReleaseRailStatus => ReleaseState switch
    {
        ReleaseVerificationState.Running => "検証中",
        ReleaseVerificationState.Passed => "完了",
        ReleaseVerificationState.Failed => "失敗",
        _ => "待機",
    };

    public string ReleaseBanner => ReleaseState switch
    {
        ReleaseVerificationState.Running => "候補カタログを検証しています",
        ReleaseVerificationState.Passed => "リリース準備が完了しました",
        ReleaseVerificationState.Failed => "整合検証に失敗しました",
        _ when projectionIsStale => "状態を再取得してから検証してください",
        _ when projection is null => "曲情報とカタログを先に読み込んでください",
        _ when !ReleaseInputsReady => "リリース前の残件があります",
        _ => "候補カタログを検証できます",
    };

    public string ReleaseBannerTone => ReleaseState switch
    {
        ReleaseVerificationState.Passed => "good",
        ReleaseVerificationState.Failed => "bad",
        ReleaseVerificationState.NotRun when !ReleaseInputsReady || projectionIsStale => "warn",
        _ => "info",
    };

    public IReadOnlyList<ReleaseMetric> ReleaseMetrics =>
    [
        CountMetric("未収集", projection?.ReleaseReadiness.Uncollected, "曲", "ジャケット収集", 1),
        CountMetric("未レビュー", projection?.ReleaseReadiness.Unreviewed, "件", "AI 補助レビュー", 2),
        CountMetric("近似 M7 欠落", projection?.ReleaseReadiness.NearM7Missing, "曲", "近似 M7 収集", 3,
            projection?.NearJackets.Status == "unavailable" ? NearInventoryReason : null),
        new("bind-master / release-pair", ReleaseState switch
        {
            ReleaseVerificationState.Running => "検証中",
            ReleaseVerificationState.Passed => "整合 OK",
            ReleaseVerificationState.Failed => "失敗",
            _ => "未検証",
        }, ReleaseState switch
        {
            ReleaseVerificationState.Passed => "good",
            ReleaseVerificationState.Failed => "bad",
            _ => "",
        }, "候補と M4 master DB"),
    ];

    private bool ReleaseInputsReady => projection is not null && HasReleasePrerequisites(projection);

    private static ReleaseMetric CountMetric(
        string title, ReleaseReadinessCount? condition, string unit, string link, int tabIndex, string? reason = null) =>
        condition is { Status: not "unavailable", Count: int count }
            ? new(title, $"{count:N0} {unit}", count == 0 ? "good" : "warn", Link: $"{link} ↗", TabIndex: tabIndex)
            : new(title, "集計不可", "warn", reason ?? "", $"{link} ↗", tabIndex);

    private static bool HasReleasePrerequisites(ReviewProjection value) =>
        value.ProjectionSchemaVersion == 7
        && value.ReleaseReadiness.Uncollected is { Count: 0, Status: "passed" }
        && value.ReleaseReadiness.Unreviewed is { Count: 0, Status: "passed" }
        && value.ReleaseReadiness.NearM7Missing is { Count: 0, Status: "passed" };

    public async Task VerifyReleaseAsync(CancellationToken cancellationToken = default)
    {
        if (!CanVerifyRelease || projection is not { } displayed)
        {
            return;
        }

        ReviewProjection preflight;
        var hasExclusiveAccess = false;
        checkingReleaseInputs = true;
        OnPropertyChanged(nameof(CanVerifyRelease));
        try
        {
            preflight = await ReadReleaseInputsAsync(cancellationToken);
            if (!CanChangeCollectorData || !ReferenceEquals(displayed, projection))
            {
                return;
            }
            if (!HasReleasePrerequisites(preflight) || !SameReleaseInputs(displayed, preflight))
            {
                InvalidateReleaseVerification("入力または前提条件が変わりました。状態を再取得してから検証してください。");
                MarkProjectionStale(writeConfirmed: false, reason: "入力が変わりました。表示は更新前の状態です。");
                return;
            }
            IsBusy = true;
            hasExclusiveAccess = true;
            ResetReleaseStages();
            releaseCandidate = releaseVerificationService.SelectCandidatePath();
            releaseCandidateBound = false;
            releaseMasterVersion = preflight.Master.MasterVersion;
            ReleaseState = ReleaseVerificationState.Running;
            releaseNotice = "";
            StatusTitle = "候補を検証中";
            StatusMessage = "候補を生成し、M4 master DB との整合を確認します。";
            NotifyReleaseVerification();

            var result = await releaseVerificationService.RunAsync(
                releaseCandidate, releaseMasterVersion, (index, stage) =>
                {
                    releaseStages[index] = stage;
                    if (index == 1 && stage.State == ReleaseVerificationState.Passed)
                    {
                        releaseCandidateBound = true;
                        OnPropertyChanged(nameof(ReleaseCandidateLabel));
                    }
                }, cancellationToken);
            if (result.State == ReleaseVerificationState.Failed)
            {
                ReleaseState = ReleaseVerificationState.Failed;
                releaseNotice = $"{result.Command} · {result.Detail}" + (releaseCandidateBound
                    ? " 候補は未検証のまま保持しました。次回は未作成の候補パスを使用します。" : "");
                StatusTitle = "整合検証失敗";
                StatusMessage = releaseNotice;
                return;
            }

            var current = await ReadReleaseInputsAsync(cancellationToken);
            if (!HasReleasePrerequisites(current) || !SameReleaseInputs(preflight, current))
            {
                InvalidateRunningRelease("検証中に入力または前提条件が変わりました。", inputsChanged: true);
                return;
            }
            ReleaseState = ReleaseVerificationState.Passed;
            releaseNotice = "候補の schema・identity・master version の整合を確認しました。";
            StatusTitle = "リリース準備完了";
            StatusMessage = releaseNotice;
        }
        catch (Exception exception)
        {
            var reason = exception is OperationCanceledException
                ? "入力の確認を取り消しました。"
                : $"入力を確認できませんでした。{exception.Message}";
            if (hasExclusiveAccess)
            {
                InvalidateRunningRelease(reason);
            }
            else if (ReferenceEquals(displayed, projection) && CanChangeCollectorData)
            {
                InvalidateReleaseVerification(reason);
                MarkProjectionStale(writeConfirmed: false);
            }
        }
        finally
        {
            checkingReleaseInputs = false;
            if (hasExclusiveAccess)
            {
                IsBusy = false;
            }
            NotifyReleaseVerification();
        }
    }

    private async Task<ReviewProjection> ReadReleaseInputsAsync(CancellationToken cancellationToken)
    {
        var current = await projectionService.LoadAsync(
            fixedDatabasePaths.MasterPath, fixedDatabasePaths.CatalogPath, cancellationToken);
        if (!ReleaseVerificationService.PathMatches(current.Master.Path, fixedDatabasePaths.MasterPath)
            || !ReleaseVerificationService.PathMatches(current.Catalog.Path, fixedDatabasePaths.CatalogPath))
        {
            throw new InvalidOperationException("Projection v7 の入力パスが固定 DB パスと一致しません。");
        }
        return current;
    }

    private static bool SameReleaseInputs(ReviewProjection previous, ReviewProjection current) =>
        previous.Master.MasterVersion == current.Master.MasterVersion
        && previous.Master.SourceHash == current.Master.SourceHash
        && string.Equals(previous.Master.Path, current.Master.Path, StringComparison.OrdinalIgnoreCase)
        && string.Equals(previous.Catalog.Path, current.Catalog.Path, StringComparison.OrdinalIgnoreCase)
        && previous.Catalog.CatalogIdentity == current.Catalog.CatalogIdentity
        && previous.Catalog.CreatedAt == current.Catalog.CreatedAt
        && previous.Catalog.SchemaVersion == current.Catalog.SchemaVersion
        && previous.Catalog.CurrentFeatureExtractorVersion == current.Catalog.CurrentFeatureExtractorVersion
        && previous.ReleaseReadiness.Uncollected == current.ReleaseReadiness.Uncollected
        && previous.ReleaseReadiness.Unreviewed == current.ReleaseReadiness.Unreviewed
        && previous.ReleaseReadiness.NearM7Missing == current.ReleaseReadiness.NearM7Missing
        && previous.NearJackets.Reason == current.NearJackets.Reason
        && previous.ResultTextFeatures.Songs.SequenceEqual(current.ResultTextFeatures.Songs)
        && ReferenceRevisions(previous).SequenceEqual(ReferenceRevisions(current));

    private static IEnumerable<(string, int, string, string?)> ReferenceRevisions(ReviewProjection value) =>
        value.ReviewReferences.Select(reference =>
            (reference.ReferenceId, reference.Revision, reference.CurrentStatus, reference.CurrentSongId));

    private void InvalidateRunningRelease(string reason, bool inputsChanged = false)
    {
        ReleaseState = ReleaseVerificationState.NotRun;
        var candidateNotice = releaseCandidateBound ? " 候補は未検証のまま保持しました。" : "";
        releaseNotice = $"{reason}{candidateNotice} 状態を再取得してから検証してください。";
        StatusTitle = "リリース検証失効";
        StatusMessage = releaseNotice;
        MarkProjectionStale(writeConfirmed: false,
            reason: inputsChanged ? "入力が変わりました。表示は更新前の状態です。" : null);
    }

    private void InvalidateReleaseVerification(string? reason = null)
    {
        if (ReleaseState == ReleaseVerificationState.NotRun && releaseCandidate is null && reason is null)
        {
            return;
        }
        ReleaseState = ReleaseVerificationState.NotRun;
        releaseCandidate = null;
        releaseCandidateBound = false;
        releaseMasterVersion = null;
        releaseNotice = reason ?? "入力を更新する操作を開始しました。候補を生成して再検証してください。";
        ResetReleaseStages();
        NotifyReleaseVerification();
    }

    private void ResetReleaseStages()
    {
        var index = 0;
        foreach (var stage in ReleaseVerificationService.WaitingStages())
        {
            releaseStages[index++] = stage;
        }
    }

    private void NotifyReleaseVerification()
    {
        OnPropertyChanged(nameof(ReleaseState));
        OnPropertyChanged(nameof(ReleaseRailStatus));
        OnPropertyChanged(nameof(ReleaseMetrics));
        OnPropertyChanged(nameof(ReleaseCandidatePath));
        OnPropertyChanged(nameof(ReleaseCandidateLabel));
        OnPropertyChanged(nameof(ReleaseMasterVersion));
        OnPropertyChanged(nameof(HasReleaseMasterVersion));
        OnPropertyChanged(nameof(ReleaseNotice));
        OnPropertyChanged(nameof(HasReleaseNotice));
        NotifyReleaseGate();
    }

    private void NotifyReleaseGate()
    {
        OnPropertyChanged(nameof(CanVerifyRelease));
        OnPropertyChanged(nameof(ReleaseBanner));
        OnPropertyChanged(nameof(ReleaseBannerTone));
    }
}
