using System.Runtime.InteropServices;
using System.Threading.Channels;
using DDRGpScoreViewer.Diagnostics;

namespace DDRGpScoreViewer.Capture;

public sealed class LiveMonitoringCaptureService(
    IContinuousGraphicsCaptureAdapter captureAdapter,
    ILiveResultAnalyzer resultAnalyzer,
    ReleaseLog? releaseLog = null) : ILiveMonitoringCaptureService
{
    private const int AccessDeniedHResult = unchecked((int)0x80070005);
    private const int DxgiDeviceRemovedHResult = unchecked((int)0x887A0005);
    private const int DxgiDeviceHungHResult = unchecked((int)0x887A0006);
    private const int DxgiDeviceResetHResult = unchecked((int)0x887A0007);
    private const int MaximumIdentityAttempts = 8;
    private readonly object stateLock = new();
    private IContinuousFrameSource? activeSource;
    private CancellationTokenSource? startupCancellation;
    private bool starting;
    private int stopRequested;

    public bool IsRunning
    {
        get
        {
            lock (stateLock)
            {
                return starting || activeSource is not null;
            }
        }
    }

    public async Task<CaptureSessionOperationResult> RunAsync(
        nint targetWindowHandle,
        CaptureTargetInfo target,
        IProgress<CaptureSessionProgress> progress,
        Func<CapturedFrame, LiveResultObservation, LiveCandidateProcessingContext,
            CancellationToken, Task<LiveCandidateProcessingResult>> processCandidate,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(progress);
        ArgumentNullException.ThrowIfNull(processCandidate);

        lock (stateLock)
        {
            if (starting || activeSource is not null)
            {
                return Result(
                    CaptureOperationStatus.AlreadyRunning,
                    "すでに自動記録中です。");
            }

            starting = true;
            Volatile.Write(ref stopRequested, 0);
            startupCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        }

        IContinuousFrameSource? source = null;
        var state = new LiveRunState(target, DateTimeOffset.UtcNow);
        var candidateQueue = Channel.CreateBounded<LiveCandidate>(
            new BoundedChannelOptions(1)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait,
            });
        using var workerCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        var worker = ProcessCandidatesAsync(
            candidateQueue.Reader,
            processCandidate,
            state,
            progress,
            workerCancellation.Token);
        var workerAwaited = false;

        try
        {
            if (!captureAdapter.IsSupported)
            {
                releaseLog?.Information("live_capture_unavailable", "Windows Graphics Capture is unsupported.");
                return Result(
                    CaptureOperationStatus.Unsupported,
                    "このWindowsではゲーム画面を取得できません。Windowsの更新を確認してください。");
            }
            if (captureAdapter is not ITargetedContinuousGraphicsCaptureAdapter targetedAdapter)
            {
                releaseLog?.Information("live_capture_unavailable", "Targeted capture adapter is missing.");
                return Result(
                    CaptureOperationStatus.Unsupported,
                    "自動記録を始められませんでした。アプリを再起動してお試しください。");
            }

            CancellationToken startupToken;
            lock (stateLock)
            {
                startupToken = startupCancellation!.Token;
            }
            source = await targetedAdapter.StartSessionForWindowAsync(
                targetWindowHandle,
                target,
                startupToken);
            if (source is null)
            {
                releaseLog?.Information("live_capture_unavailable", "The detected target did not produce a capture source.");
                return Result(
                    CaptureOperationStatus.Cancelled,
                    "自動記録を始められませんでした。アプリを再起動してお試しください。");
            }

            lock (stateLock)
            {
                if (Volatile.Read(ref stopRequested) != 0)
                {
                    starting = false;
                }
                else
                {
                    activeSource = source;
                    starting = false;
                }
            }

            if (Volatile.Read(ref stopRequested) != 0)
            {
                await source.StopAsync();
                return Result(
                    CaptureOperationStatus.Cancelled,
                    "自動記録を止めました。");
            }

            progress.Report(state.ToProgress("次のリザルト画面を待っています。"));
            CaptureSessionEndReason? endReason = null;
            try
            {
                await foreach (var frame in source.ReadFramesAsync(cancellationToken))
                {
                    if (Volatile.Read(ref stopRequested) != 0)
                    {
                        continue;
                    }
                    state.SetTarget(new CaptureTargetInfo(
                        frame.CaptureSource,
                        frame.Width,
                        frame.Height));
                    state.IncrementFrameCount(frame.CapturedAtUtc);
                    if (!state.ShouldSample(frame.TimestampMs))
                    {
                        continue;
                    }

                    state.IncrementSampledFrameCount();
                    LiveResultObservation observation;
                    try
                    {
                        observation = await resultAnalyzer.AnalyzeAsync(
                            frame,
                            cancellationToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception exception)
                    {
                        releaseLog?.Error("live_result_analysis_failed", exception);
                        state.DiscardFrame("このリザルトは読み取れませんでした。");
                        progress.Report(state.ToProgress(state.StatusMessage));
                        continue;
                    }

                    if (Volatile.Read(ref stopRequested) != 0)
                    {
                        continue;
                    }
                    ProcessObservation(
                        frame,
                        observation,
                        candidateQueue.Writer,
                        state,
                        progress);
                }

                endReason = await source.Completion;
                if (endReason != CaptureSessionEndReason.Stopped)
                {
                    workerCancellation.Cancel();
                }
                candidateQueue.Writer.TryComplete();
                await worker;
                workerAwaited = true;
                if (endReason != CaptureSessionEndReason.Stopped)
                {
                    return EndReasonResult(endReason.Value);
                }
                return Result(
                    CaptureOperationStatus.Cancelled,
                    "自動記録を止めました。");
            }
            catch
            {
                candidateQueue.Writer.TryComplete();
                workerCancellation.Cancel();
                await worker;
                workerAwaited = true;
                throw;
            }
        }
        catch (OperationCanceledException)
        {
            return Result(
                CaptureOperationStatus.Cancelled,
                "自動記録を止めました。");
        }
        catch (CaptureTargetClosedException exception)
        {
            releaseLog?.Error("live_capture", exception);
            return EndReasonResult(CaptureSessionEndReason.TargetClosed);
        }
        catch (CaptureInvalidSizeException exception)
        {
            releaseLog?.Error("live_capture", exception);
            return Result(
                CaptureOperationStatus.InvalidSize,
                "ゲーム画面を表示して、サイズが1280×720になっていることを確認してください。");
        }
        catch (CaptureResizedException exception)
        {
            releaseLog?.Error("live_capture", exception);
            return EndReasonResult(CaptureSessionEndReason.Resized);
        }
        catch (CaptureDeviceLostException exception)
        {
            releaseLog?.Error("live_capture", exception);
            return EndReasonResult(CaptureSessionEndReason.DeviceLost);
        }
        catch (COMException exception) when (exception.HResult == AccessDeniedHResult)
        {
            releaseLog?.Error("live_capture", exception);
            return Result(
                CaptureOperationStatus.AccessDenied,
                "ゲーム画面の取得が許可されていません。Windowsの設定を確認してください。");
        }
        catch (COMException exception) when (IsDeviceLost(exception.HResult))
        {
            releaseLog?.Error("live_capture", exception);
            return EndReasonResult(CaptureSessionEndReason.DeviceLost);
        }
        catch (UnauthorizedAccessException exception)
        {
            releaseLog?.Error("live_capture", exception);
            return Result(
                CaptureOperationStatus.AccessDenied,
                "ゲーム画面の取得が許可されていません。Windowsの設定を確認してください。");
        }
        catch (Exception exception)
        {
            releaseLog?.Error("live_capture_failed", exception);
            return Result(CaptureOperationStatus.Failed, "ゲーム画面を取得できなくなったため、自動記録を止めました。タスクトレイから「自動記録を始める」をお試しください。");
        }
        finally
        {
            if (!workerAwaited)
            {
                candidateQueue.Writer.TryComplete();
                workerCancellation.Cancel();
                try
                {
                    await worker;
                }
                catch (OperationCanceledException)
                {
                    // The run is already ending; the boundary result is reported above.
                }
            }

            lock (stateLock)
            {
                starting = false;
                startupCancellation?.Dispose();
                startupCancellation = null;
                if (ReferenceEquals(activeSource, source))
                {
                    activeSource = null;
                }
            }
            if (source is not null)
            {
                await source.DisposeAsync();
            }
        }
    }

    public async Task StopAsync()
    {
        IContinuousFrameSource? source;
        lock (stateLock)
        {
            source = activeSource;
            Volatile.Write(ref stopRequested, 1);
            if (starting)
            {
                startupCancellation?.Cancel();
            }
        }
        if (source is not null)
        {
            await source.StopAsync();
        }
    }

    private void ProcessObservation(
        CapturedFrame frame,
        LiveResultObservation observation,
        ChannelWriter<LiveCandidate> candidateWriter,
        LiveRunState state,
        IProgress<CaptureSessionProgress> progress)
    {
        if (!observation.IsResultScreen)
        {
            var finalCandidate = state.ObserveNonResultScreen(observation);
            if (finalCandidate is not null)
            {
                WriteCandidate(finalCandidate, candidateWriter, state);
            }
            progress.Report(state.ToProgress(state.StatusMessage));
            return;
        }

        state.IncrementResultFrameCount();
        if ((string.IsNullOrWhiteSpace(observation.Score) && observation.DigitRecognitions is null) ||
            ((observation.FormalEvidence is not null || observation.DigitRecognitions is not null) &&
                AppOwnedResultEventFingerprint.TryCreate(observation, requireIdentity: false) is null))
        {
            releaseLog?.Information("live_result_discarded", observation.Reason);
            state.ObserveInvalidResult("このリザルトは読み取れませんでした。");
            progress.Report(state.ToProgress(state.StatusMessage));
            return;
        }

        state.SetLatestFrame(frame);
        var candidate = state.ObserveResult(observation);
        if (candidate is null)
        {
            progress.Report(state.ToProgress(state.StatusMessage));
            return;
        }

        WriteCandidate(candidate, candidateWriter, state);
        progress.Report(state.ToProgress(state.StatusMessage));
    }

    private static void WriteCandidate(
        LiveCandidate candidate,
        ChannelWriter<LiveCandidate> candidateWriter,
        LiveRunState state)
    {
        if (candidateWriter.TryWrite(candidate))
        {
            state.IncrementConfirmedCandidateCount();
            state.IncrementPendingCandidateCount();
            state.SetStatus(
                candidate.FinalizeUnresolved
                    ? "このリザルトは読み取れませんでした。"
                    : "リザルトを確認しています...");
        }
        else
        {
            state.FailCandidate(candidate);
            state.IncrementDiscardedFrameCount();
            state.IncrementCandidateQueueDropCount();
            state.SetStatus(
                "このリザルトは読み取れませんでした。");
        }
    }

    private async Task ProcessCandidatesAsync(
        ChannelReader<LiveCandidate> candidateReader,
        Func<CapturedFrame, LiveResultObservation, LiveCandidateProcessingContext,
            CancellationToken, Task<LiveCandidateProcessingResult>> processCandidate,
        LiveRunState state,
        IProgress<CaptureSessionProgress> progress,
        CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var queuedCandidate in candidateReader.ReadAllAsync(cancellationToken))
            {
                state.DecrementPendingCandidateCount();
                LiveCandidate? candidate = queuedCandidate;
                while (candidate is not null)
                {
                    if (Volatile.Read(ref stopRequested) != 0)
                    {
                        state.FailCandidate(candidate);
                        state.IncrementDiscardedFrameCount();
                        state.SetStatus("自動記録を止めました。");
                        progress.Report(state.ToProgress(state.StatusMessage));
                        return;
                    }
                    state.SetActiveCandidate(true);
                    state.SetStatus(candidate.FinalizeUnresolved
                        ? "このリザルトは読み取れませんでした。"
                        : "リザルトを読み取っています...");
                    progress.Report(state.ToProgress(state.StatusMessage));
                    try
                    {
                        var result = await processCandidate(
                            candidate.Frame,
                            candidate.Observation,
                            new LiveCandidateProcessingContext(candidate.FinalizeUnresolved),
                            cancellationToken);
                        candidate = state.CompleteCandidate(candidate, result);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception exception)
                    {
                        if (candidate is not null)
                        {
                            state.FailCandidate(candidate);
                        }
                        releaseLog?.Error("live_result_processing_failed", exception);
                        state.SetStatus("このリザルトは読み取れませんでした。");
                        candidate = null;
                    }
                    finally
                    {
                        state.SetActiveCandidate(false);
                        progress.Report(state.ToProgress(state.StatusMessage));
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Abnormal capture boundaries discard in-flight live candidates.
        }
    }

    private CaptureSessionOperationResult EndReasonResult(CaptureSessionEndReason reason)
    {
        releaseLog?.Information("live_capture_ended", $"reason={reason}");
        return reason switch
        {
            CaptureSessionEndReason.TargetClosed => Result(
                CaptureOperationStatus.TargetClosed,
                "ゲーム画面が閉じたため、自動記録を止めました。"),
            CaptureSessionEndReason.Resized => Result(
                CaptureOperationStatus.Resized,
                "ゲーム画面のサイズが変わったため、自動記録を止めました。1280×720に戻して再開してください。"),
            CaptureSessionEndReason.DeviceLost => Result(
                CaptureOperationStatus.DeviceLost,
                "ゲーム画面を取得できなくなったため、自動記録を止めました。タスクトレイから「自動記録を始める」をお試しください。"),
            CaptureSessionEndReason.Failed => Result(
                CaptureOperationStatus.Failed,
                "ゲーム画面を取得できなくなったため、自動記録を止めました。タスクトレイから「自動記録を始める」をお試しください。"),
            _ => throw new ArgumentOutOfRangeException(nameof(reason)),
        };
    }

    private static bool IsDeviceLost(int hresult) =>
        hresult is DxgiDeviceRemovedHResult or DxgiDeviceHungHResult or DxgiDeviceResetHResult;

    private static CaptureSessionOperationResult Result(
        CaptureOperationStatus status,
        string message) => new(status, message);

    private sealed record LiveCandidate(
        CapturedFrame Frame,
        LiveResultObservation Observation,
        string ResultKey,
        int Attempt,
        bool FinalizeUnresolved = false,
        int EventGeneration = 0);

    private sealed class LiveRunState(CaptureTargetInfo target, DateTimeOffset startedAtUtc)
    {
        private readonly object gate = new();
        private CaptureTargetInfo target = target;
        private string statusMessage = "次のリザルト画面を待っています。";
        private long? lastSampleTimestampMs;
        private string? candidateScore;
        private string? candidateEventId;
        private int candidateStreak;
        private int nonResultStreak;
        private readonly HashSet<string> activeResultKeys = new(StringComparer.Ordinal);
        private IReadOnlyList<double>? resultSceneFeature;
        private string? inFlightResultKey;
        private int resultEventGeneration;
        private int inFlightEventGeneration;
        private int pendingRetryEventGeneration;
        private string? pendingRetryResultKey;
        private string? pendingRetryEventId;
        private CapturedFrame? pendingRetryFrame;
        private LiveResultObservation? pendingRetryObservation;
        private int pendingRetryAttempt;
        private bool resultMissing;
        private int frameCount;
        private int sampledFrameCount;
        private int resultFrameCount;
        private int confirmedCandidateCount;
        private int discardedFrameCount;
        private int pendingCandidateCount;
        private int candidateQueueDropCount;
        private int activeCandidate;

        public DateTimeOffset StartedAtUtc { get; } = startedAtUtc;
        public string StatusMessage
        {
            get
            {
                lock (gate)
                {
                    return statusMessage;
                }
            }
        }

        public void SetTarget(CaptureTargetInfo value)
        {
            lock (gate)
            {
                target = value;
            }
        }

        public void IncrementFrameCount(DateTimeOffset capturedAtUtc)
        {
            Interlocked.Increment(ref frameCount);
            lock (gate)
            {
                latestEventAtUtc = capturedAtUtc;
            }
        }

        public void IncrementSampledFrameCount() => Interlocked.Increment(ref sampledFrameCount);
        public void IncrementResultFrameCount() => Interlocked.Increment(ref resultFrameCount);
        public void IncrementConfirmedCandidateCount() =>
            Interlocked.Increment(ref confirmedCandidateCount);
        public void IncrementDiscardedFrameCount() =>
            Interlocked.Increment(ref discardedFrameCount);
        public void IncrementPendingCandidateCount() =>
            Interlocked.Increment(ref pendingCandidateCount);
        public void DecrementPendingCandidateCount() =>
            Interlocked.Decrement(ref pendingCandidateCount);
        public void IncrementCandidateQueueDropCount() =>
            Interlocked.Increment(ref candidateQueueDropCount);

        public void DiscardFrame(string message)
        {
            lock (gate)
            {
                statusMessage = message;
            }
            Interlocked.Increment(ref discardedFrameCount);
        }

        public void SetActiveCandidate(bool value) =>
            Volatile.Write(ref activeCandidate, value ? 1 : 0);

        public bool ShouldSample(long timestampMs)
        {
            lock (gate)
            {
                if (lastSampleTimestampMs is { } previous && timestampMs - previous < 1_000)
                {
                    return false;
                }
                lastSampleTimestampMs = timestampMs;
                return true;
            }
        }

        public LiveCandidate? ObserveNonResultScreen(LiveResultObservation observation)
        {
            lock (gate)
            {
                candidateScore = null;
                candidateEventId = null;
                candidateStreak = 0;
                // A detection failure is not a screen transition. Require both
                // absent RESULT structure and a changed, nonuniform jacket area.
                var scene = observation.ResultSceneFeature;
                var departed = !observation.HasResultStructure && scene is not null &&
                    resultSceneFeature is not null && scene.Count == resultSceneFeature.Count &&
                    scene.Zip(resultSceneFeature, (current, previous) => Math.Abs(current - previous)).Average() > 0.20;
                nonResultStreak = departed ? nonResultStreak + 1 : 0;
                if (nonResultStreak >= 2)
                {
                    activeResultKeys.Clear();
                    resultMissing = true;
                    resultEventGeneration++;
                    resultSceneFeature = null;
                    statusMessage = "次のリザルト画面を待っています。";
                    if (inFlightResultKey is null && pendingRetryResultKey is not null)
                    {
                        return CreateFinalUnresolvedCandidate();
                    }
                }
                else
                {
                    statusMessage = "次のリザルト画面を待っています。";
                }
            }
            Interlocked.Increment(ref discardedFrameCount);
            return null;
        }

        public void ObserveInvalidResult(string message)
        {
            lock (gate)
            {
                nonResultStreak = 0;
                resultMissing = false;
                candidateScore = null;
                candidateEventId = null;
                candidateStreak = 0;
                statusMessage = message;
            }
            Interlocked.Increment(ref discardedFrameCount);
        }

        public LiveCandidate? ObserveResult(LiveResultObservation observation)
        {
            lock (gate)
            {
                nonResultStreak = 0;
                resultMissing = false;
                resultSceneFeature = observation.ResultSceneFeature ?? resultSceneFeature;
                var resultKey = AppOwnedResultEventFingerprint.TryCreate(
                        observation,
                        requireIdentity: false) ??
                    $"{observation.Score}\u001f{observation.TitleSignature}";
                if (activeResultKeys.Contains(resultKey))
                {
                    candidateScore = null;
                    candidateStreak = 0;
                    statusMessage =
                        "次のリザルト画面を待っています。";
                    Interlocked.Increment(ref discardedFrameCount);
                    return null;
                }
                if (inFlightResultKey == resultKey && inFlightEventGeneration == resultEventGeneration)
                {
                    pendingRetryFrame = LatestFrame;
                    pendingRetryObservation = observation;
                    statusMessage =
                        "リザルトを確認しています...";
                    Interlocked.Increment(ref discardedFrameCount);
                    return null;
                }
                if (pendingRetryResultKey == resultKey && pendingRetryEventGeneration == resultEventGeneration)
                {
                    var eventId = pendingRetryEventId ??= ConfirmedResultEventId.Create();
                    var attempt = pendingRetryAttempt + 1;
                    pendingRetryAttempt = attempt;
                    pendingRetryFrame = LatestFrame;
                    pendingRetryObservation = observation with { ConfirmedEventId = eventId };
                    inFlightResultKey = resultKey;
                    inFlightEventGeneration = resultEventGeneration;
                    pendingRetryResultKey = null;
                    return new LiveCandidate(
                        LatestFrame,
                        pendingRetryObservation,
                        resultKey,
                        attempt,
                        FinalizeUnresolved: attempt >= MaximumIdentityAttempts,
                        EventGeneration: resultEventGeneration);
                }

                if (candidateScore == observation.Score)
                {
                    candidateStreak++;
                }
                else
                {
                    candidateScore = observation.Score;
                    candidateEventId = ConfirmedResultEventId.Create();
                    candidateStreak = 1;
                }

                if (candidateStreak < 2)
                {
                    statusMessage =
                        "リザルトを確認しています...";
                    return null;
                }

                var confirmedEventId = candidateEventId ??= ConfirmedResultEventId.Create();
                candidateScore = null;
                candidateEventId = null;
                candidateStreak = 0;
                inFlightResultKey = resultKey;
                inFlightEventGeneration = resultEventGeneration;
                pendingRetryFrame = LatestFrame;
                pendingRetryObservation = observation with { ConfirmedEventId = confirmedEventId };
                pendingRetryAttempt = 1;
                return new LiveCandidate(
                    LatestFrame,
                    pendingRetryObservation,
                    resultKey,
                    Attempt: 1,
                    EventGeneration: resultEventGeneration);
            }
        }

        public LiveCandidate? CompleteCandidate(
            LiveCandidate candidate,
            LiveCandidateProcessingResult result)
        {
            lock (gate)
            {
                if (inFlightResultKey == candidate.ResultKey && inFlightEventGeneration == candidate.EventGeneration)
                {
                    inFlightResultKey = null;
                }
                // A late completion belongs to the departed screen. It cannot
                // suppress or replace the new screen's candidate or retry state.
                if (candidate.EventGeneration != resultEventGeneration)
                {
                    return result.Disposition == LiveCandidateProcessingDisposition.RetryIdentity && !candidate.FinalizeUnresolved
                        ? candidate with { FinalizeUnresolved = true, Attempt = candidate.Attempt + 1 }
                        : null;
                }
                if (result.Disposition == LiveCandidateProcessingDisposition.RetryIdentity &&
                    !candidate.FinalizeUnresolved)
                {
                    pendingRetryResultKey = candidate.ResultKey;
                    pendingRetryEventGeneration = candidate.EventGeneration;
                    pendingRetryEventId = candidate.Observation.ConfirmedEventId;
                    pendingRetryFrame ??= candidate.Frame;
                    pendingRetryObservation ??= candidate.Observation;
                    pendingRetryAttempt = candidate.Attempt;
                    statusMessage =
                        "リザルトをもう一度確認しています...";
                    return resultMissing ? CreateFinalUnresolvedCandidate() : null;
                }

                if (!resultMissing)
                {
                    // Completed also includes unresolved workflow results. A
                    // later completion must not replace the earlier saved key.
                    activeResultKeys.Add(candidate.ResultKey);
                }
                ClearPendingRetry();
                return null;
            }
        }

        public void FailCandidate(LiveCandidate candidate)
        {
            lock (gate)
            {
                if (inFlightResultKey == candidate.ResultKey && inFlightEventGeneration == candidate.EventGeneration)
                {
                    inFlightResultKey = null;
                }
                if (candidate.EventGeneration == resultEventGeneration)
                {
                    ClearPendingRetry();
                }
            }
        }

        private LiveCandidate CreateFinalUnresolvedCandidate()
        {
            var resultKey = pendingRetryResultKey!;
            var eventId = pendingRetryEventId ?? ConfirmedResultEventId.Create();
            var observation =
                (pendingRetryObservation ?? throw new InvalidOperationException(
                    "Pending retry observation is missing.")) with
                {
                    ConfirmedEventId = eventId,
                };
            var frame = pendingRetryFrame ?? throw new InvalidOperationException(
                "Pending retry frame is missing.");
            var attempt = pendingRetryAttempt + 1;
            inFlightResultKey = resultKey;
            inFlightEventGeneration = pendingRetryEventGeneration;
            pendingRetryResultKey = null;
            return new LiveCandidate(
                frame,
                observation,
                resultKey,
                attempt,
                FinalizeUnresolved: true,
                EventGeneration: pendingRetryEventGeneration);
        }

        private void ClearPendingRetry()
        {
            pendingRetryResultKey = null;
            pendingRetryEventId = null;
            pendingRetryFrame = null;
            pendingRetryObservation = null;
            pendingRetryAttempt = 0;
        }

        // The candidate frame is assigned immediately before ObserveResult is called.
        public CapturedFrame LatestFrame { get; private set; } = null!;

        public void SetLatestFrame(CapturedFrame frame) => LatestFrame = frame;

        public void SetStatus(string message)
        {
            lock (gate)
            {
                statusMessage = message;
            }
        }

        public CaptureSessionProgress ToProgress(string message)
        {
            lock (gate)
            {
                return new CaptureSessionProgress(
                    target,
                    Volatile.Read(ref frameCount),
                    StartedAtUtc,
                    latestEventAtUtc,
                    Volatile.Read(ref sampledFrameCount),
                    Volatile.Read(ref resultFrameCount),
                    Volatile.Read(ref confirmedCandidateCount),
                    Volatile.Read(ref discardedFrameCount),
                    Math.Max(0, Volatile.Read(ref pendingCandidateCount)),
                    Volatile.Read(ref candidateQueueDropCount),
                    message);
            }
        }

        private DateTimeOffset latestEventAtUtc = startedAtUtc;
    }
}
