using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;

namespace JacketCatalogCollector;

public sealed record ResultTextPreview(BitmapSource Frame, BitmapSource Title, BitmapSource Artist);
public sealed record ResultTextReceipt(int Inserted, int Duplicate);

public interface IResultTextService
{
    Task<ResultTextPreview> PreviewAsync(byte[] png, CancellationToken cancellationToken);
    Task<ResultTextReceipt> RegisterAsync(
        byte[] png, string songId, ProjectionMaster master, bool live, CancellationToken cancellationToken);
}

public sealed class PythonResultTextService(
    IProcessRunner processRunner, CollectorDatabasePaths paths, string pythonExecutable = "python")
    : IResultTextService
{
    public const string RoiVersion = "m7-result-title-artist-roi-v1";

    public async Task<ResultTextPreview> PreviewAsync(byte[] png, CancellationToken cancellationToken)
    {
        using var receipt = await RunAsync(png, ["preview"], cancellationToken);
        var payload = receipt.RootElement;
        if (payload.GetProperty("roi_version").GetString() != RoiVersion)
            throw new InvalidOperationException("RESULT preview returned an unsupported ROI version.");
        using var stream = new MemoryStream(png, writable: false);
        var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        if (decoder.Frames.Count != 1 || decoder.Frames[0] is not { PixelWidth: 1280, PixelHeight: 720 } frame)
            throw new InvalidOperationException("RESULT preview must be one 1280×720 PNG frame.");
        frame.Freeze();
        return new ResultTextPreview(frame, Crop("song_title"), Crop("artist"));

        BitmapSource Crop(string field)
        {
            var bounds = payload.GetProperty(field).EnumerateArray().Select(value => value.GetInt32()).ToArray();
            if (bounds.Length != 4 || bounds[0] < 0 || bounds[1] < 0 || bounds[2] <= 0 || bounds[3] <= 0
                || bounds[0] > frame.PixelWidth - bounds[2] || bounds[1] > frame.PixelHeight - bounds[3])
            {
                throw new InvalidOperationException("RESULT preview returned invalid ROI bounds.");
            }
            var crop = new CroppedBitmap(frame, new Int32Rect(bounds[0], bounds[1], bounds[2], bounds[3]));
            crop.Freeze();
            return crop;
        }
    }

    public async Task<ResultTextReceipt> RegisterAsync(
        byte[] png, string songId, ProjectionMaster master, bool live, CancellationToken cancellationToken)
    {
        using var receipt = await RunAsync(png,
            ["register", "--master-db", paths.MasterPath, "--catalog", paths.CatalogPath,
             "--song-id", songId, "--master-version", master.MasterVersion, "--source-hash", master.SourceHash,
             "--input-kind", live ? "live" : "local"], cancellationToken);
        var payload = receipt.RootElement;
        var inserted = payload.GetProperty("inserted_feature_count").GetInt32();
        var duplicate = payload.GetProperty("duplicate_feature_count").GetInt32();
        if (inserted is < 0 or > 2 || duplicate != 2 - inserted
            || payload.GetProperty("master_version").GetString() != master.MasterVersion
            || payload.GetProperty("accepted_row_count").GetInt32() != 1
            || payload.GetProperty("catalog_schema_version").GetInt32() != 1)
        {
            throw new InvalidOperationException("RESULT registration returned an invalid receipt.");
        }
        return new ResultTextReceipt(inserted, duplicate);
    }

    private async Task<JsonDocument> RunAsync(
        byte[] png, string[] arguments, CancellationToken cancellationToken)
    {
        var result = await processRunner.RunAsync(
            new ProcessRequest(pythonExecutable, ["-X", "utf8", "-m", "tools.vision_poc.collector_result_text", .. arguments],
                paths.RepositoryRoot, png), cancellationToken);
        if (result.ExitCode != 0)
            throw new InvalidOperationException(result.StandardError.Trim());
        return JsonDocument.Parse(result.StandardOutput);
    }
}

internal sealed class ResultTextWindowCapture(
    IWindowEnumerator windows, IWindowCaptureSessionFactory factory, ICaptureDispatcher dispatcher)
{
    public bool IsCurrent(WindowCandidate candidate) =>
        windows.TryGetSnapshot(candidate.Identity.Handle) is { IsVisible: true, IsMinimized: false } current
        && NativeWindowEnumerator.IsDdrGpTarget(current) && candidate.Identity.IsSameTarget(current);

    public async Task<byte[]> TakeAsync(WindowCandidate candidate, CancellationToken cancellationToken)
    {
        if (!IsCurrent(candidate))
            throw new InvalidOperationException("ddr-konaste の 1280×720 ウィンドウを選び直してください。");

        var coordinator = new WindowCaptureCoordinator(windows, factory, dispatcher, ringCapacity: 1);
        var next = new TaskCompletionSource<RawCaptureFrame?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void FrameReceived(object? sender, RawCaptureFrame frame) => next.TrySetResult(frame);
        void StateChanged(object? sender, CaptureLifecycleSnapshot state)
        {
            if (state.State is CaptureLifecycleState.Failed or CaptureLifecycleState.Stopped)
                next.TrySetResult(null);
        }
        coordinator.FrameReceived += FrameReceived;
        coordinator.SnapshotChanged += StateChanged;
        RawCaptureFrame? frame;
        try
        {
            if (!await coordinator.StartAsync(candidate, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new InvalidOperationException(coordinator.Snapshot.Message);
            }
            frame = await next.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        }
        finally
        {
            coordinator.FrameReceived -= FrameReceived;
            coordinator.SnapshotChanged -= StateChanged;
            await coordinator.StopAsync();
        }
        if (frame is null || !IsCurrent(candidate) || coordinator.Snapshot.EndReason != CaptureEndReason.ExplicitStop)
        {
            throw new InvalidOperationException("RESULT の取得中に対象ウィンドウの接続またはサイズが変わりました。");
        }
        if (frame is { Width: 1280, Height: 720 })
            return frame.PngBytes;
        var bounds = NativeWindowEnumerator.GetClientFrameBounds(candidate.Identity.Handle, frame.Width, frame.Height)
            ?? throw new InvalidOperationException("キャプチャ画像から 1280×720 のクライアント領域を取得できません。");
        using var source = new MemoryStream(frame.PngBytes, writable: false);
        var bitmap = BitmapFrame.Create(source, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(new CroppedBitmap(bitmap, bounds)));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }
}
