using DDRGpScoreViewer.Data;
using DDRGpScoreViewer.Diagnostics;
using DDRGpScoreViewer.ViewModels;
using Xunit;

namespace DDRGpScoreViewer.Tests;

public sealed class ApplicationRestartTests
{
    [Fact]
    public void BuildStartInfo_preserves_arguments_and_waits_for_the_current_process()
    {
        var startInfo = ApplicationRestartCoordinator.BuildStartInfo(
            currentProcessId: 1234,
            arguments:
            [
                "--sample",
                "value with spaces",
                "--ddrgp-wait-for-process=99",
            ],
            processPath: @"C:\Apps\DDRGpScoreViewer.exe",
            workingDirectory: @"C:\Apps");

        Assert.Equal(@"C:\Apps\DDRGpScoreViewer.exe", startInfo.FileName);
        Assert.Equal(@"C:\Apps", startInfo.WorkingDirectory);
        Assert.False(startInfo.UseShellExecute);
        Assert.Equal(
            [
                "--sample",
                "value with spaces",
                "--ddrgp-wait-for-process=1234",
            ],
            startInfo.ArgumentList);
    }

    [Fact]
    public async Task WaitForPreviousProcessAsync_ignores_invalid_process_arguments()
    {
        await ApplicationRestartCoordinator.WaitForPreviousProcessAsync(
            ["--ddrgp-wait-for-process=not-a-process-id"]);
        await ApplicationRestartCoordinator.WaitForPreviousProcessAsync(
            ["--ddrgp-wait-for-process=2147483647"]);
    }

    [Fact]
    public void Restart_failure_displays_manual_reopen_guidance_and_logs_details()
    {
        using var fixture = new DatabaseFixture();
        using var log = new ReleaseLog(fixture.DirectoryPath);
        var viewModel = new MainViewModel(new ScoreViewerRepository(), releaseLog: log);

        viewModel.SetLanguageChangeRestartFailureStatus(new InvalidOperationException("fixture executable path"));

        Assert.Equal("設定を保存しましたが、自動再起動に失敗しました。アプリを手動で開き直してください。", viewModel.SettingsStatusMessage);
        Assert.Contains("fixture executable path", File.ReadAllText(Path.Combine(fixture.DirectoryPath, "gp-score-log.log")));
    }
}
