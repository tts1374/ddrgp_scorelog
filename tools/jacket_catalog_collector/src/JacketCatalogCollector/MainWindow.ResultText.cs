using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace JacketCatalogCollector;

public partial class MainWindow
{
    private readonly NativeWindowEnumerator resultWindowEnumerator = new(captureCandidatePreviews: false);
    private readonly ResultTextWindowCapture resultWindowCapture;
    private readonly DispatcherTimer resultWindowTimer;
    private Task? resultOperation;

    private void SelectResultSong_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: NearJacketSide side } && CanStartOperation())
            viewModel.SelectResultSong(side);
    }

    private void ResultLiveMode_Click(object sender, RoutedEventArgs e) => viewModel.SetResultMode(png: false);

    private void ResultPngMode_Click(object sender, RoutedEventArgs e) => viewModel.SetResultMode(png: true);

    private void ResultWindow_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (viewModel?.HasLiveResult == true)
            viewModel.ClearResultInput();
    }

    private async void ScanResultWindows_Click(object sender, RoutedEventArgs e)
    {
        await RunOperationAsync(async token =>
        {
            viewModel.ClearResultInput();
            viewModel.BeginDiagnostics("ddr-konaste を検索中");
            try
            {
                ResultWindow.SelectedItem = null;
                var windows = await resultWindowEnumerator.EnumerateAsync(token);
                ResultWindow.ItemsSource = windows;
                var message = windows.Count == 0
                    ? "クライアント領域が 1280×720 の ddr-konaste が見つかりません。"
                    : "取り込むウィンドウを選択してください。";
                viewModel.ClearResultInput(message, error: windows.Count == 0);
            }
            catch (Exception exception)
            {
                viewModel.ClearResultInput(exception.Message, error: true);
            }
            finally
            {
                viewModel.EndDiagnostics("ウィンドウ検索終了", viewModel.ResultNotice);
            }
        });
    }

    private async void CaptureResult_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartOperation() || ResultWindow.SelectedItem is not WindowCandidate candidate)
            return;
        var operation = RunOperationAsync(token => viewModel.AcquireResultAsync(
            ct => resultWindowCapture.TakeAsync(candidate, ct), live: true, token));
        resultOperation = operation;
        await operation;
        resultOperation = null;
        if (!captureShutdownComplete && viewModel.HasLiveResult)
        {
            CheckResultWindow(this, EventArgs.Empty);
            if (viewModel.HasLiveResult)
                resultWindowTimer.Start();
        }
    }

    private async void OpenResultPng_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartOperation() || !viewModel.CanAcquireResult)
            return;
        viewModel.ClearResultInput();
        var dialog = new OpenFileDialog
        {
            Title = "RESULT 画面 PNG を選択",
            Filter = "PNG ファイル|*.png|すべてのファイル|*.*",
            Multiselect = false,
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true)
        {
            viewModel.ClearResultInput("PNG の選択を取り消しました。");
            return;
        }
        var operation = RunOperationAsync(token => viewModel.AcquireResultAsync(
            ct => File.ReadAllBytesAsync(dialog.FileName, ct), live: false, token));
        resultOperation = operation;
        await operation;
        resultOperation = null;
    }

    private void StopResult_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.CanStopResult)
            operationCancellation?.Cancel();
    }

    private async void RegisterResult_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartOperation())
            return;
        if (viewModel.HasLiveResult)
            CheckResultWindow(this, EventArgs.Empty);
        var operation = RunOperationAsync(_ => viewModel.RegisterResultAsync());
        resultOperation = operation;
        await operation;
        resultOperation = null;
    }

    private void CheckResultWindow(object? sender, EventArgs e)
    {
        if (viewModel.HasLiveResult && (ResultWindow.SelectedItem is not WindowCandidate candidate
            || !resultWindowCapture.IsCurrent(candidate)))
        {
            viewModel.ClearResultInput("対象ウィンドウの接続またはサイズが変わりました。", error: true);
            ResultWindow.SelectedItem = null;
        }
        if (!viewModel.HasLiveResult)
            resultWindowTimer.Stop();
    }
}
