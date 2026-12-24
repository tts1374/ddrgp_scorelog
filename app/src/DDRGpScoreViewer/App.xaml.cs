using System.Windows;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using DDRGpScoreViewer.Data;
using DDRGpScoreViewer.Diagnostics;
using DDRGpScoreViewer.Models;
using DDRGpScoreViewer.Tray;
using DDRGpScoreViewer.ViewModels;

namespace DDRGpScoreViewer;

public partial class App : System.Windows.Application
{
    private MainWindow? mainWindow;
    private ApplicationLifecycleCoordinator? lifecycle;
    private SingleInstanceCoordinator? singleInstance;
    private ReleaseLog? releaseLog;
    private PropertyChangedEventHandler? viewModelPropertyChanged;
    private Action<UnresolvedCaptureNotification>? unresolvedCaptureNotificationRequested;
    private Action<UnresolvedCaptureNotification>? unresolvedCaptureDiagnosticRecorded;
    private Action<CaptureSaveEventResult>? captureSaveDiagnosticRecorded;

    public App()
    {
        SQLitePCL.Batteries_V2.Init();
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DispatcherUnhandledException += (_, args) =>
            releaseLog?.Error("unhandled_dispatcher_exception", args.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception exception)
            {
                releaseLog?.Error("unhandled_process_exception", exception);
            }
        };
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        await ApplicationRestartCoordinator.WaitForPreviousProcessAsync(e.Args);
        singleInstance = SingleInstanceCoordinator.Acquire();
        if (!singleInstance.IsPrimary)
        {
            Shutdown();
            return;
        }

        var paths = ViewerDatabasePaths.ResolveDefault();
        ReferenceDataSetUpdateResult? referenceDataSetResult = null;
        ReferenceDataSetManager? referenceDataSetManager = null;
        try
        {
            paths.EnsureDefaultDirectories();
            var startupSettings = new LocalUserSettingsStore(paths.UserSettingsPath).Load();
            Localization.Configure(startupSettings?.Language ?? UserSettings.Defaults.Language);
            ThemeManager.Apply(startupSettings?.Theme ?? UserSettings.DefaultTheme);
            releaseLog = new ReleaseLog(paths.LogsDirectory);
            releaseLog.Information(
                "application_start",
                $"app_version={Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "unknown"}; environment={paths.Environment}");
            TemporaryDataCleanup.Cleanup(paths);

            if (paths.Environment == ViewerDatabaseEnvironment.Production)
            {
                referenceDataSetManager = new ReferenceDataSetManager();
                var packageReferenceDirectory = Path.Combine(AppContext.BaseDirectory, "ReferenceData");
                var packageResult = referenceDataSetManager.InstallPackageDataSet(
                    packageReferenceDirectory,
                    paths);
                releaseLog.Information("reference_data_set_package", $"status={packageResult.Status}; {packageResult.Message}");
                referenceDataSetResult = packageResult;
            }

            var migrationResult = new ScoreDatabaseMigrationService().MigrateIfSupported(paths.ScoreDatabasePath);
            releaseLog.Information("score_db_migration", $"succeeded={migrationResult.Succeeded}; migrated={migrationResult.Migrated}; {migrationResult.Message}");
        }
        catch (Exception exception)
        {
            releaseLog?.Error("startup_preparation_failed", exception);
        }

        mainWindow = new MainWindow(paths, releaseLog: releaseLog);
        var trayIcon = new WindowsTrayIconService();
        lifecycle = new ApplicationLifecycleCoordinator(
            trayIcon,
            StartMonitoringAsync,
            () => mainWindow.StopMonitoringAsync(),
            ShowMainWindow,
            ShutdownApplication,
            () => mainWindow.RequestApplicationExit(),
            releaseLog);
        mainWindow.SetLanguageChangeRestartHandler(RestartAfterLanguageChangeAsync);
        mainWindow.SetApplicationUpdateExitHandlers(
            lifecycle.PrepareForApplicationUpdateAsync,
            lifecycle.ExitAsync,
            ShutdownApplication);
        unresolvedCaptureDiagnosticRecorded = notification =>
        {
            var reasons = notification.Reasons is { Count: > 0 }
                ? string.Join(" / ", notification.Reasons.Distinct(StringComparer.Ordinal))
                : "unspecified";
            releaseLog?.Information(
                "capture_save_unresolved",
                $"event_id={notification.EventId}; reasons={reasons}");
        };
        captureSaveDiagnosticRecorded = eventResult =>
        {
            releaseLog?.LevelRecognition(eventResult);
        };
        unresolvedCaptureNotificationRequested = notification =>
        {
            lifecycle.NotifyUnresolvedCapture(notification);
        };
        mainWindow.ViewModel.UnresolvedCaptureDiagnosticRecorded +=
            unresolvedCaptureDiagnosticRecorded;
        mainWindow.ViewModel.CaptureSaveDiagnosticRecorded +=
            captureSaveDiagnosticRecorded;
        mainWindow.ViewModel.UnresolvedCaptureNotificationRequested +=
            unresolvedCaptureNotificationRequested;
        viewModelPropertyChanged = (_, args) =>
        {
            if (args.PropertyName is nameof(MainViewModel.CurrentMonitoringState) or
                nameof(MainViewModel.CanStartMonitoring) or nameof(MainViewModel.CanStopMonitoring))
            {
                UpdateTrayState();
            }
            if (args.PropertyName == nameof(MainViewModel.CurrentMonitoringState))
            {
                releaseLog?.Information(
                    "monitoring_state",
                    $"state={mainWindow.ViewModel.CurrentMonitoringState}; reason={mainWindow.ViewModel.MonitoringReason}");
            }
            else if (args.PropertyName == nameof(MainViewModel.MonitoringResults))
            {
                releaseLog?.Information("save_result", mainWindow.ViewModel.MonitoringResultsDisplay);
            }
            else if (args.PropertyName == nameof(MainViewModel.ApplicationUpdateStatusMessage))
            {
                releaseLog?.Information(
                    "application_update",
                    $"title={mainWindow.ViewModel.ApplicationUpdateStatusTitle}; version={mainWindow.ViewModel.ApplicationUpdateVersion}; message={mainWindow.ViewModel.ApplicationUpdateStatusMessage}");
            }
        };
        mainWindow.ViewModel.PropertyChanged += viewModelPropertyChanged;
        await mainWindow.RestoreSavedPathsAsync();
        mainWindow.ApplyConfiguredStartupPage();
        if (referenceDataSetResult is not null)
        {
            mainWindow.ViewModel.ApplyReferenceDataSetUpdateResult(referenceDataSetResult);
        }
        releaseLog?.Information(
            "database_validation",
            $"master={mainWindow.ViewModel.MasterDatabaseStatus}; catalog={mainWindow.ViewModel.CatalogDatabaseStatus}; score_status={mainWindow.ViewModel.StatusTitle}");
        UpdateTrayState();
        mainWindow.Show();
        _ = mainWindow.ViewModel.ResumeWebBestSyncAsync(
            mainWindow.ApplicationExitToken);
        if (referenceDataSetManager is not null)
        {
            mainWindow.ViewModel.SetReferenceDataUpdateInProgress(true);
            await StartReferenceDataSetUpdate(
                referenceDataSetManager,
                paths,
                mainWindow.ApplicationExitToken);
        }
        _ = mainWindow.CheckForApplicationUpdateAsync(mainWindow.ApplicationExitToken);
        mainWindow.StartAutomaticMonitoring();
        singleInstance.Listen(() => Dispatcher.BeginInvoke(ShowMainWindow));
    }

    private async Task StartReferenceDataSetUpdate(
        ReferenceDataSetManager referenceDataSetManager,
        ViewerDatabasePaths paths,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await referenceDataSetManager.UpdateFromGitHubReleaseAsync(
                paths,
                cancellationToken);
            releaseLog?.Information(
                "reference_data_set_network",
                $"status={result.Status}; {result.Message}");
            if (mainWindow is null || mainWindow.ViewModel.IsApplicationExitRequested)
            {
                return;
            }

            mainWindow.ViewModel.ApplyReferenceDataSetUpdateResult(result);
            if ((result.Status is ReferenceDataSetUpdateStatus.Installed or ReferenceDataSetUpdateStatus.Updated) &&
                mainWindow.ViewModel.CurrentMonitoringState is not (
                    MonitoringState.Starting or
                    MonitoringState.SelectingTarget or
                    MonitoringState.Monitoring or
                    MonitoringState.Stopping))
            {
                await mainWindow.RestoreSavedPathsAsync();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            releaseLog?.Information("reference_data_set_network", "status=cancelled; application exit requested");
        }
        catch (Exception exception)
        {
            releaseLog?.Error("reference_data_set_network_failed", exception);
        }
        finally
        {
            mainWindow?.ViewModel.SetReferenceDataUpdateInProgress(false);
        }
    }

    private async Task StartMonitoringAsync()
    {
        ShowMainWindow();
        if (mainWindow is not null)
        {
            await mainWindow.StartMonitoringFromTrayAsync();
        }
    }

    private void ShowMainWindow()
    {
        if (mainWindow is null)
        {
            return;
        }
        mainWindow.Show();
        mainWindow.WindowState = WindowState.Normal;
        mainWindow.Activate();
    }

    private void UpdateTrayState()
    {
        if (mainWindow is null || lifecycle is null)
        {
            return;
        }
        var viewModel = mainWindow.ViewModel;
        lifecycle.UpdateMonitoringState(
            viewModel.CurrentMonitoringState,
            viewModel.MonitoringStateDisplay,
            viewModel.MonitoringResults,
            viewModel.MonitoringReason,
            new TrayMenuState(viewModel.CanStartMonitoring, viewModel.CanStopMonitoring));
    }

    private void ShutdownApplication()
    {
        releaseLog?.Information("application_exit", "監視と進行中処理を停止し、明示終了します。");
        mainWindow?.PrepareForApplicationExit();
        Shutdown();
    }

    private async Task<bool> RestartAfterLanguageChangeAsync()
    {
        if (lifecycle is null)
        {
            return false;
        }

        try
        {
            ApplicationRestartCoordinator.StartAfterCurrentProcessExit(Environment.ProcessId);
            await lifecycle.ExitAsync();
            return true;
        }
        catch (Exception exception)
        {
            releaseLog?.Error("language_change_restart_failed", exception);
            return false;
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        releaseLog?.Information("windows_session_ending", $"reason={e.ReasonSessionEnding}");
        mainWindow?.RequestApplicationExit();
        _ = lifecycle?.ExitAsync();
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (mainWindow is not null && viewModelPropertyChanged is not null)
        {
            mainWindow.ViewModel.PropertyChanged -= viewModelPropertyChanged;
            viewModelPropertyChanged = null;
        }
        if (mainWindow is not null && unresolvedCaptureNotificationRequested is not null)
        {
            mainWindow.ViewModel.UnresolvedCaptureNotificationRequested -=
                unresolvedCaptureNotificationRequested;
            unresolvedCaptureNotificationRequested = null;
        }
        if (mainWindow is not null && unresolvedCaptureDiagnosticRecorded is not null)
        {
            mainWindow.ViewModel.UnresolvedCaptureDiagnosticRecorded -=
                unresolvedCaptureDiagnosticRecorded;
            unresolvedCaptureDiagnosticRecorded = null;
        }
        if (mainWindow is not null && captureSaveDiagnosticRecorded is not null)
        {
            mainWindow.ViewModel.CaptureSaveDiagnosticRecorded -=
                captureSaveDiagnosticRecorded;
            captureSaveDiagnosticRecorded = null;
        }
        lifecycle?.Dispose();
        singleInstance?.Dispose();
        releaseLog?.Dispose();
        ThemeManager.Stop();
        base.OnExit(e);
    }
}
