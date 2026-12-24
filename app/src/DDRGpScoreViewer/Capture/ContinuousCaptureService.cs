using System.IO;
using System.Runtime.InteropServices;
using DDRGpScoreViewer.Diagnostics;

namespace DDRGpScoreViewer.Capture;

public sealed class ContinuousCaptureService(
    IContinuousGraphicsCaptureAdapter captureAdapter,
    ICaptureSessionOutputWriter outputWriter,
    ReleaseLog? releaseLog = null) :
    IMonitoringContinuousCaptureService,
    ITargetedMonitoringContinuousCaptureService
{
    private const int AccessDeniedHResult = unchecked((int)0x80070005);
    private const int DxgiDeviceRemovedHResult = unchecked((int)0x887A0005);
    private const int DxgiDeviceHungHResult = unchecked((int)0x887A0006);
    private const int DxgiDeviceResetHResult = unchecked((int)0x887A0007);
    private readonly object stateLock = new();
    private IContinuousFrameSource? activeSource;
    private CancellationTokenSource? startupCancellation;
    private bool starting;
    private bool stopRequested;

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
        nint ownerWindowHandle,
        CancellationToken cancellationToken = default) =>
        await RunCoreAsync(ownerWindowHandle, null, cancellationToken);

    public async Task<CaptureSessionOperationResult> RunAsync(
        nint ownerWindowHandle,
        IProgress<CaptureSessionProgress> progress,
        CancellationToken cancellationToken = default) =>
        await RunCoreAsync(ownerWindowHandle, progress, cancellationToken);

    public Task<CaptureSessionOperationResult> RunAsync(
        nint targetWindowHandle,
        CaptureTargetInfo target,
        IProgress<CaptureSessionProgress> progress,
        CancellationToken cancellationToken = default)
    {
        if (captureAdapter is not ITargetedContinuousGraphicsCaptureAdapter)
        {
            return Task.FromResult(Result(
                CaptureOperationStatus.Unsupported,
                "自動記録を始められませんでした。アプリを再起動してお試しください。"));
        }

        return RunCoreAsync(
            ownerWindowHandle: 0,
            progress,
            cancellationToken,
            targetWindowHandle,
            target);
    }

    private async Task<CaptureSessionOperationResult> RunCoreAsync(
        nint ownerWindowHandle,
        IProgress<CaptureSessionProgress>? progress,
        CancellationToken cancellationToken,
        nint? targetWindowHandle = null,
        CaptureTargetInfo? requestedTarget = null)
    {
        lock (stateLock)
        {
            if (starting || activeSource is not null)
            {
                return Result(
                    CaptureOperationStatus.AlreadyRunning,
                    "すでに自動記録中です。");
            }
            starting = true;
            stopRequested = false;
            startupCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        }

        IContinuousFrameSource? source = null;
        try
        {
            if (!captureAdapter.IsSupported)
            {
                return Result(
                    CaptureOperationStatus.Unsupported,
                    "このWindowsではゲーム画面を取得できません。Windowsの更新を確認してください。");
            }

            CancellationToken startupToken;
            lock (stateLock)
            {
                startupToken = startupCancellation!.Token;
            }
            source = targetWindowHandle is { } targetHandle
                ? await ((ITargetedContinuousGraphicsCaptureAdapter)captureAdapter)
                    .StartSessionForWindowAsync(
                        targetHandle,
                        requestedTarget!,
                        startupToken)
                : await captureAdapter.StartSessionAsync(ownerWindowHandle, startupToken);
            if (source is null)
            {
                return Result(
                    CaptureOperationStatus.Cancelled,
                    targetWindowHandle is not null
                        ? "自動記録を始められませんでした。アプリを再起動してお試しください。"
                        : "対象windowの選択をキャンセルしました。");
            }

            lock (stateLock)
            {
                if (stopRequested)
                {
                    starting = false;
                }
                else
                {
                    activeSource = source;
                    starting = false;
                }
            }

            if (stopRequested)
            {
                await source.StopAsync();
                return Result(
                    CaptureOperationStatus.Cancelled,
                    "自動記録を止めました。");
            }

            var startedAtUtc = DateTimeOffset.UtcNow;
            var target = source is IContinuousFrameSourceMetadata metadata
                ? metadata.Target
                : requestedTarget ?? new CaptureTargetInfo("選択済みwindow", 0, 0);
            progress?.Report(new CaptureSessionProgress(
                target,
                0,
                startedAtUtc,
                startedAtUtc));

            var transaction = await BeginOutputAsync(cancellationToken);
            try
            {
                await foreach (var frame in source.ReadFramesAsync(cancellationToken))
                {
                    await WriteFrameAsync(transaction, frame, cancellationToken);
                    target = new CaptureTargetInfo(frame.CaptureSource, frame.Width, frame.Height);
                    progress?.Report(new CaptureSessionProgress(
                        target,
                        transaction.FrameCount,
                        startedAtUtc,
                        frame.CapturedAtUtc));
                }

                var endReason = await source.Completion;
                if (endReason != CaptureSessionEndReason.Stopped)
                {
                    return EndReasonResult(endReason);
                }
                if (transaction.FrameCount == 0)
                {
                    return Result(
                        CaptureOperationStatus.Cancelled,
                        "自動記録を止めました。");
                }

                var output = await CompleteOutputAsync(transaction, cancellationToken);
                return new CaptureSessionOperationResult(
                    CaptureOperationStatus.Saved,
                    $"{output.FrameCount}フレームを保存しました: {output.DirectoryPath}",
                    output);
            }
            finally
            {
                await DisposeOutputAsync(transaction);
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
            releaseLog?.Error("continuous_capture", exception);
            return EndReasonResult(CaptureSessionEndReason.TargetClosed);
        }
        catch (CaptureInvalidSizeException exception)
        {
            releaseLog?.Error("continuous_capture", exception);
            return Result(
                CaptureOperationStatus.InvalidSize,
                "ゲーム画面を表示して、サイズが1280×720になっていることを確認してください。");
        }
        catch (CaptureResizedException exception)
        {
            releaseLog?.Error("continuous_capture", exception);
            return EndReasonResult(CaptureSessionEndReason.Resized);
        }
        catch (CaptureDeviceLostException exception)
        {
            releaseLog?.Error("continuous_capture", exception);
            return EndReasonResult(CaptureSessionEndReason.DeviceLost);
        }
        catch (IOException exception)
        {
            releaseLog?.Error("continuous_capture_write_failed", exception);
            return Result(
                CaptureOperationStatus.WriteFailed,
                "ゲーム画面を保存できませんでした。空き容量を確認してください。");
        }
        catch (COMException exception) when (exception.HResult == AccessDeniedHResult)
        {
            releaseLog?.Error("continuous_capture", exception);
            return Result(
                CaptureOperationStatus.AccessDenied,
                "ゲーム画面の取得が許可されていません。Windowsの設定を確認してください。");
        }
        catch (COMException exception) when (IsDeviceLost(exception.HResult))
        {
            releaseLog?.Error("continuous_capture", exception);
            return EndReasonResult(CaptureSessionEndReason.DeviceLost);
        }
        catch (UnauthorizedAccessException exception)
        {
            releaseLog?.Error("continuous_capture", exception);
            return Result(
                CaptureOperationStatus.AccessDenied,
                "ゲーム画面の取得が許可されていません。Windowsの設定を確認してください。");
        }
        catch (Exception exception)
        {
            releaseLog?.Error("continuous_capture_failed", exception);
            return Result(CaptureOperationStatus.Failed, "ゲーム画面を取得できなくなったため、自動記録を止めました。タスクトレイから「自動記録を始める」をお試しください。");
        }
        finally
        {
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
            if (starting)
            {
                stopRequested = true;
                startupCancellation?.Cancel();
            }
        }
        if (source is not null)
        {
            await source.StopAsync();
        }
    }

    private CaptureSessionOperationResult EndReasonResult(CaptureSessionEndReason reason)
    {
        releaseLog?.Information("continuous_capture_ended", $"reason={reason}");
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

    private async Task<ICaptureSessionOutputTransaction> BeginOutputAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            return await outputWriter.BeginAsync(cancellationToken);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw OutputAccessException(exception);
        }
    }

    private static async Task WriteFrameAsync(
        ICaptureSessionOutputTransaction transaction,
        CapturedFrame frame,
        CancellationToken cancellationToken)
    {
        try
        {
            await transaction.WriteFrameAsync(frame, cancellationToken);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw OutputAccessException(exception);
        }
    }

    private static async Task<CaptureSessionOutput> CompleteOutputAsync(
        ICaptureSessionOutputTransaction transaction,
        CancellationToken cancellationToken)
    {
        try
        {
            return await transaction.CompleteAsync(cancellationToken);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw OutputAccessException(exception);
        }
    }

    private static async ValueTask DisposeOutputAsync(
        ICaptureSessionOutputTransaction transaction)
    {
        try
        {
            await transaction.DisposeAsync();
        }
        catch (UnauthorizedAccessException exception)
        {
            throw OutputAccessException(exception);
        }
    }

    private static IOException OutputAccessException(UnauthorizedAccessException exception) =>
        new("Capture session output access was denied.", exception);

    private static CaptureSessionOperationResult Result(
        CaptureOperationStatus status,
        string message) => new(status, message);
}
