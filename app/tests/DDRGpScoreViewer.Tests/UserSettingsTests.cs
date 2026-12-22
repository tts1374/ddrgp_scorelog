using System.Security.Cryptography;
using System.Text;
using DDRGpScoreViewer;
using DDRGpScoreViewer.Data;
using DDRGpScoreViewer.Models;
using DDRGpScoreViewer.ViewModels;
using Xunit;

namespace DDRGpScoreViewer.Tests;

public sealed class UserSettingsTests
{
    [Fact]
    public void Local_store_round_trips_supported_values_without_a_bom()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"ddrgp-user-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "user-settings.json");
        try
        {
            var expected = new UserSettings(
                StartMonitoringOnLaunch: false,
                NotifyUnresolvedResults: false,
                DefaultPlayStyle: UserSettings.DoublePlayStyle,
                StartupPage: UserSettings.HistoryStartupPage,
                Language: UserSettings.KoreanLanguage,
                BestBrowseMode: UserSettings.VersionBrowseMode,
                BestLevel: "level_17",
                BestVersion: "DDR WORLD",
                BestGoal: "AA+",
                Theme: UserSettings.DarkTheme);
            var store = new LocalUserSettingsStore(path);

            store.Save(expected);

            Assert.Equal(expected, store.Load());
            var bytes = File.ReadAllBytes(path);
            Assert.True(bytes.Length > 0);
            Assert.NotEqual(0xEF, bytes[0]);
            Assert.EndsWith("\n", File.ReadAllText(path, new UTF8Encoding(false)));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData(UserSettings.JapaneseLanguage)]
    [InlineData(UserSettings.EnglishLanguage)]
    [InlineData(UserSettings.KoreanLanguage)]
    public void New_environment_language_follows_the_operating_system_locale(
        string language)
    {
        var locale = language switch
        {
            UserSettings.JapaneseLanguage => "ja-JP",
            UserSettings.KoreanLanguage => "ko-KR",
            _ => "en-US",
        };

        Assert.Equal(language, UserSettings.ForNewEnvironment(locale).Language);
    }

    [Theory]
    [InlineData("テーマ", "画面の色", "App colors", "화면 색상")]
    [InlineData("システム", "Windowsに合わせる", "Follow Windows", "Windows에 맞추기")]
    [InlineData("ライト", "明るい", "Light", "밝게")]
    [InlineData("ダーク", "暗い", "Dark", "어둡게")]
    public void Theme_settings_labels_are_translated_for_supported_languages(
        string japaneseText,
        string japaneseDisplay,
        string englishText,
        string koreanText)
    {
        Assert.Equal(japaneseDisplay, Localization.GetForLanguage(japaneseText, UserSettings.JapaneseLanguage));
        Assert.Equal(englishText, Localization.GetForLanguage(japaneseText, UserSettings.EnglishLanguage));
        Assert.Equal(koreanText, Localization.GetForLanguage(japaneseText, UserSettings.KoreanLanguage));
    }

    [Fact]
    public void Missing_language_and_legacy_startup_page_are_read_as_japanese_and_codes()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"ddrgp-user-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "user-settings.json");
        try
        {
            File.WriteAllText(
                path,
                "{\n" +
                "  \"StartMonitoringOnLaunch\": true,\n" +
                "  \"NotifyUnresolvedResults\": true,\n" +
                "  \"DefaultPlayStyle\": \"SINGLE\",\n" +
                "  \"StartupPage\": \"自己ベスト\"\n" +
                "}\n",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var loaded = new LocalUserSettingsStore(path).Load();

            Assert.NotNull(loaded);
            Assert.Equal(UserSettings.JapaneseLanguage, loaded.Language);
            Assert.Equal(UserSettings.BestStartupPage, loaded.StartupPage);
            Assert.Equal(UserSettings.DefaultTheme, loaded.Theme);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void Unsupported_saved_language_falls_back_to_english()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"ddrgp-user-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "user-settings.json");
        try
        {
            File.WriteAllText(
                path,
                "{\n" +
                "  \"StartMonitoringOnLaunch\": true,\n" +
                "  \"NotifyUnresolvedResults\": true,\n" +
                "  \"DefaultPlayStyle\": \"SINGLE\",\n" +
                "  \"StartupPage\": \"home\",\n" +
                "  \"Language\": \"fr\"\n" +
                "}\n",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var loaded = new LocalUserSettingsStore(path).Load();

            Assert.NotNull(loaded);
            Assert.Equal(UserSettings.EnglishLanguage, loaded.Language);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void Unsupported_saved_theme_normalizes_to_system_without_resetting_other_values()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"ddrgp-user-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "user-settings.json");
        try
        {
            File.WriteAllText(
                path,
                "{\n" +
                "  \"StartMonitoringOnLaunch\": false,\n" +
                "  \"NotifyUnresolvedResults\": true,\n" +
                "  \"DefaultPlayStyle\": \"DOUBLE\",\n" +
                "  \"StartupPage\": \"history\",\n" +
                "  \"BestBrowseMode\": \"version\",\n" +
                "  \"BestVersion\": \"DDR WORLD\",\n" +
                "  \"Theme\": \"purple\"\n" +
                "}\n",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var loaded = new LocalUserSettingsStore(path).Load();

            Assert.NotNull(loaded);
            Assert.False(loaded.StartMonitoringOnLaunch);
            Assert.Equal(UserSettings.DoublePlayStyle, loaded.DefaultPlayStyle);
            Assert.Equal(UserSettings.HistoryStartupPage, loaded.StartupPage);
            Assert.Equal(UserSettings.VersionBrowseMode, loaded.BestBrowseMode);
            Assert.Equal("DDR WORLD", loaded.BestVersion);
            Assert.Equal(UserSettings.DefaultTheme, loaded.Theme);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void Invalid_saved_best_browse_values_fall_back_to_all_defaults()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"ddrgp-user-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "user-settings.json");
        try
        {
            File.WriteAllText(
                path,
                "{\n" +
                "  \"StartMonitoringOnLaunch\": true,\n" +
                "  \"NotifyUnresolvedResults\": true,\n" +
                "  \"DefaultPlayStyle\": \"SINGLE\",\n" +
                "  \"StartupPage\": \"home\",\n" +
                "  \"BestBrowseMode\": \"unsupported\",\n" +
                "  \"BestLevel\": \"level_20\",\n" +
                "  \"BestVersion\": \"unsupported\",\n" +
                "  \"BestGoal\": \"invalid\"\n" +
                "}\n",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var viewModel = new MainViewModel(
                new ScoreViewerRepository(),
                userSettingsStore: new LocalUserSettingsStore(path));
            viewModel.RestoreUserSettings();

            AssertDefaults(viewModel);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void Invalid_saved_goal_falls_back_to_AAA_without_resetting_other_browse_state()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"ddrgp-user-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "user-settings.json");
        try
        {
            File.WriteAllText(
                path,
                "{\n" +
                "  \"StartMonitoringOnLaunch\": true,\n" +
                "  \"NotifyUnresolvedResults\": true,\n" +
                "  \"DefaultPlayStyle\": \"SINGLE\",\n" +
                "  \"StartupPage\": \"home\",\n" +
                "  \"BestBrowseMode\": \"goal\",\n" +
                "  \"BestLevel\": \"level_17\",\n" +
                "  \"BestVersion\": \"DDR WORLD\",\n" +
                "  \"BestGoal\": \"invalid\"\n" +
                "}\n",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var viewModel = new MainViewModel(
                new ScoreViewerRepository(),
                userSettingsStore: new LocalUserSettingsStore(path));
            viewModel.RestoreUserSettings();

            Assert.Equal(UserSettings.GoalBrowseMode, viewModel.BestBrowseMode);
            Assert.Equal(UserSettings.DefaultBestGoal, viewModel.BestGoalFilter);
            Assert.Equal("level_17", viewModel.BestLevelFilter);
            Assert.Equal("DDR WORLD", viewModel.BestVersionFilter);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void Localization_translates_supported_languages_and_falls_back_to_the_base_text()
    {
        Assert.Equal("ホーム", Localization.GetForLanguage("ホーム", UserSettings.JapaneseLanguage));
        Assert.Equal("Home", Localization.GetForLanguage("ホーム", UserSettings.EnglishLanguage));
        Assert.Equal("홈", Localization.GetForLanguage("ホーム", UserSettings.KoreanLanguage));
        Assert.Equal(
            "Record status is not aggregated for song-title searches.",
            Localization.GetForLanguage(
                "曲名検索では記録状況を集計しません",
                UserSettings.EnglishLanguage));
        Assert.Equal(
            "곡명 검색에서는 기록 현황을 집계하지 않습니다.",
            Localization.GetForLanguage(
                "曲名検索では記録状況を集計しません",
                UserSettings.KoreanLanguage));
        Assert.Equal(
            "未登録の表示文言",
            Localization.GetForLanguage("未登録の表示文言", UserSettings.EnglishLanguage));
    }

    [Theory]
    [InlineData("公開ページを開く", "Open public page", "공개 페이지 열기")]
    [InlineData("公開ページ", "Public page", "공개 페이지")]
    [InlineData(
        "公開ページを開けませんでした。既定のブラウザーを確認してください。",
        "Could not open the public page. Check your default browser.",
        "공개 페이지를 열 수 없습니다. 기본 브라우저를 확인하세요.")]
    public void Public_player_page_strings_are_translated_for_supported_languages(
        string japaneseText,
        string englishText,
        string koreanText)
    {
        Assert.Equal(japaneseText, Localization.GetForLanguage(japaneseText, UserSettings.JapaneseLanguage));
        Assert.Equal(englishText, Localization.GetForLanguage(japaneseText, UserSettings.EnglishLanguage));
        Assert.Equal(koreanText, Localization.GetForLanguage(japaneseText, UserSettings.KoreanLanguage));
    }

    [Theory]
    [InlineData("プレー記録（07:00切り替え）", "プレー記録（07:00切り替え）", "play records (07:00 boundary)", "플레이 기록 (07:00 전환)")]
    [InlineData("保存済みプレーの件数", "保存済みプレーの件数", "Saved play count", "저장된 플레이 수")]
    [InlineData("総ノーツ数", "総ノーツ数", "Total notes", "총 노트 수")]
    [InlineData("各判定数の合計", "各判定数の合計", "Sum of all judgment counts", "각 판정 수 합계")]
    [InlineData("消費カロリー", "消費カロリー", "Calories burned", "소비 칼로리")]
    [InlineData("プレーごとの消費カロリー合計", "プレーごとの消費カロリー合計", "Total calories burned across plays", "플레이별 소비 칼로리 합계")]
    [InlineData("今日の記録をコピー", "今日の記録をコピー", "Copy today’s records", "오늘 기록 복사")]
    [InlineData("今日のプレー", "今日のプレー", "Today’s play", "오늘 플레이")]
    [InlineData("毎朝7時に切り替わります", "毎朝7時に切り替わります", "Resets every morning at 7", "매일 아침 7시에 바뀝니다")]
    [InlineData("プレー前の自己ベストとの差", "プレー前の自己ベストとの差", "Change from your best before this play", "이번 플레이 전 개인 최고 기록과의 차이")]
    [InlineData("コピーしました", "コピーしました", "Copied", "복사했습니다")]
    [InlineData("コピーできませんでした", "コピーできませんでした", "Could not copy", "복사하지 못했습니다")]
    public void Home_recap_strings_are_translated_for_supported_languages(
        string japaneseText,
        string japaneseDisplay,
        string englishText,
        string koreanText)
    {
        Assert.Equal(japaneseDisplay, Localization.GetForLanguage(japaneseText, UserSettings.JapaneseLanguage));
        Assert.Equal(englishText, Localization.GetForLanguage(japaneseText, UserSettings.EnglishLanguage));
        Assert.Equal(koreanText, Localization.GetForLanguage(japaneseText, UserSettings.KoreanLanguage));
    }

    [Theory]
    [InlineData("待機中", "待機中", "Waiting", "대기 중")]
    [InlineData("監視中", "自動記録中", "Recording automatically", "자동 기록 중")]
    [InlineData("手動停止済み", "自動記録を一時停止中", "Recording paused", "자동 기록 일시 중지")]
    [InlineData("監視開始不可", "自動記録を始められません", "Cannot start recording", "자동 기록을 시작할 수 없습니다")]
    [InlineData("capture失敗", "画面を取得できません", "Cannot capture game screen", "게임 화면을 가져올 수 없습니다")]
    [InlineData("workflow失敗", "記録できませんでした", "Could not save result", "결과를 기록하지 못했습니다")]
    public void Monitoring_state_labels_are_translated_for_supported_languages(
        string japaneseText,
        string japaneseDisplay,
        string englishText,
        string koreanText)
    {
        Assert.Equal(japaneseDisplay, Localization.GetForLanguage(japaneseText, UserSettings.JapaneseLanguage));
        Assert.Equal(englishText, Localization.GetForLanguage(japaneseText, UserSettings.EnglishLanguage));
        Assert.Equal(koreanText, Localization.GetForLanguage(japaneseText, UserSettings.KoreanLanguage));
    }

    [Theory]
    [InlineData("インポート中", "読み取り中", "Reading images", "이미지 읽는 중")]
    [InlineData("完了", "完了", "Completed", "완료")]
    [InlineData("キャンセル済み", "キャンセル済み", "Cancelled", "취소됨")]
    [InlineData(
        "データを読み込めませんでした。ファイルを確認して、もう一度お試しください。",
        "データを読み込めませんでした。ファイルを確認して、もう一度お試しください。",
        "The data could not be loaded. Check the files and try again.",
        "데이터를 불러오지 못했습니다. 파일을 확인한 후 다시 시도하세요.")]
    [InlineData(
        "インポート後の表示更新に失敗しました。保存済みデータは変更されていません。{0}",
        "インポート後の表示更新に失敗しました。保存済みデータは変更されていません。{0}",
        "The view could not be refreshed after import. Saved data was not changed. {0}",
        "가져오기 후 화면을 새로 고치지 못했습니다. 저장된 데이터는 변경되지 않았습니다. {0}")]
    public void Screenshot_import_status_strings_are_translated_for_supported_languages(
        string japaneseText,
        string japaneseDisplay,
        string englishText,
        string koreanText)
    {
        Assert.Equal(japaneseDisplay, Localization.GetForLanguage(japaneseText, UserSettings.JapaneseLanguage));
        Assert.Equal(englishText, Localization.GetForLanguage(japaneseText, UserSettings.EnglishLanguage));
        Assert.Equal(koreanText, Localization.GetForLanguage(japaneseText, UserSettings.KoreanLanguage));
    }

    [Theory]
    [InlineData("監視を開始する", "自動記録を始める", "Start recording", "자동 기록 시작")]
    [InlineData("監視を再開", "自動記録を再開", "Resume recording", "자동 기록 재개")]
    public void Monitoring_action_labels_are_translated_for_supported_languages(
        string japaneseText,
        string japaneseDisplay,
        string englishText,
        string koreanText)
    {
        Assert.Equal(japaneseDisplay, Localization.GetForLanguage(japaneseText, UserSettings.JapaneseLanguage));
        Assert.Equal(englishText, Localization.GetForLanguage(japaneseText, UserSettings.EnglishLanguage));
        Assert.Equal(koreanText, Localization.GetForLanguage(japaneseText, UserSettings.KoreanLanguage));
    }

    [Theory]
    [InlineData("DDR GRAND PRIX windowを待っています。", "DDR GRAND PRIXの起動を待っています。", "Waiting for DDR GRAND PRIX to open.", "DDR GRAND PRIX가 시작되기를 기다리고 있습니다.")]
    [InlineData("更新処理が完了しました。DDR GRAND PRIX windowを待っています。", "更新が終わりました。DDR GRAND PRIXの起動を待っています。", "Update complete. Waiting for DDR GRAND PRIX to open.", "업데이트가 완료되었습니다. DDR GRAND PRIX가 시작되기를 기다리고 있습니다.")]
    [InlineData("安定して検出したDDR GRAND PRIX windowへ監視を接続しています。", "DDR GRAND PRIXの自動記録を準備しています。", "Preparing to record DDR GRAND PRIX.", "DDR GRAND PRIX 자동 기록을 준비하고 있습니다.")]
    [InlineData("検出したDDR GRAND PRIX windowへ監視を接続しています。", "DDR GRAND PRIXの自動記録を準備しています。", "Preparing to record DDR GRAND PRIX.", "DDR GRAND PRIX 자동 기록을 준비하고 있습니다.")]
    [InlineData("frameを取得しています。", "ゲーム画面を確認しています。", "Checking the game screen.", "게임 화면을 확인하고 있습니다.")]
    [InlineData("対象windowの選択を待っています。", "記録するゲーム画面を選んでください。", "Choose the game window to record.", "기록할 게임 창을 선택해 주세요.")]
    [InlineData("停止とresource解放を待っています。", "自動記録を止めています。しばらくお待ちください。", "Stopping recording. Please wait.", "자동 기록을 중지하고 있습니다. 잠시 기다려 주세요.")]
    [InlineData("手動停止済みです。このアプリセッション中は自動再開しません。明示的に監視開始できます。", "自動記録を止めています。アプリを開き直すまで自動では再開しません。「自動記録を再開」で再開できます。", "Recording is paused. It will not restart automatically until you reopen the app. Choose “Resume recording” to resume.", "자동 기록을 중지했습니다. 앱을 다시 열기 전에는 자동으로 재개하지 않습니다. “자동 기록 재개”로 다시 시작할 수 있습니다.")]
    [InlineData("終了処理中です。新しい監視を開始しません。", "アプリを終了しています。自動記録は始まりません。", "Closing the app. Recording will not start.", "앱을 종료하고 있습니다. 자동 기록은 시작하지 않습니다.")]
    [InlineData("対象windowが消失したため安全に停止しました。再出現を待っています。", "ゲーム画面が閉じたため、自動記録を止めました。ゲームを開き直すと再開します。", "Recording stopped because the game window closed. Reopen the game to resume.", "게임 화면이 닫혀 자동 기록을 중지했습니다. 게임을 다시 열면 재개됩니다.")]
    [InlineData("対象windowの消失を確認しました。再出現を待っています。", "DDR GRAND PRIXの起動を待っています。", "Waiting for DDR GRAND PRIX to open.", "DDR GRAND PRIX가 시작되기를 기다리고 있습니다.")]
    [InlineData("対象windowの再出現を待っています。現在のwindowを推測して再接続しません。", "ゲームを開き直すと、自動記録を再開します。", "Reopen the game to resume recording.", "게임을 다시 열면 자동 기록이 재개됩니다.")]
    [InlineData("既定のDBを確認しています", "記録を読み込んでいます", "Loading your play history", "플레이 기록을 불러오고 있습니다")]
    [InlineData("監視開始", "自動記録を始める", "Start recording", "자동 기록 시작")]
    [InlineData("監視停止", "自動記録を止める", "Stop recording", "자동 기록 중지")]
    [InlineData("{0}件のプレーを正式DBへ保存しました。", "{0}件のプレーを記録しました。", "Plays recorded: {0}.", "플레이를 {0}건 기록했습니다.")]
    public void Monitoring_reason_strings_are_translated_for_supported_languages(
        string japaneseText,
        string japaneseDisplay,
        string englishText,
        string koreanText)
    {
        Assert.Equal(japaneseDisplay, Localization.GetForLanguage(japaneseText, UserSettings.JapaneseLanguage));
        Assert.Equal(englishText, Localization.GetForLanguage(japaneseText, UserSettings.EnglishLanguage));
        Assert.Equal(koreanText, Localization.GetForLanguage(japaneseText, UserSettings.KoreanLanguage));
    }

    [Fact]
    public void Missing_or_unreadable_settings_fall_back_to_all_defaults()
    {
        var missingStore = new MemoryUserSettingsStore(null);
        var missingViewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: missingStore);

        missingViewModel.RestoreUserSettings();

        AssertDefaults(missingViewModel);

        var unreadableViewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: new ThrowingUserSettingsStore());

        unreadableViewModel.RestoreUserSettings();

        AssertDefaults(unreadableViewModel);
    }

    [Fact]
    public void Save_and_restart_restore_settings_without_modifying_score_data()
    {
        using var fixture = new DatabaseFixture();
        var scoreHashBefore = SHA256.HashData(File.ReadAllBytes(fixture.ScorePath));
        var store = new MemoryUserSettingsStore(null);
        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            defaultDatabasePaths: ConfiguredPaths(fixture),
            userSettingsStore: store);

        viewModel.StartMonitoringOnLaunch = false;
        viewModel.NotifyUnresolvedResults = false;
        viewModel.DefaultPlayStyle = UserSettings.DoublePlayStyle;
        viewModel.StartupPage = UserSettings.BestStartupPage;
        viewModel.Language = UserSettings.EnglishLanguage;
        viewModel.Theme = UserSettings.DarkTheme;
        viewModel.BestBrowseMode = UserSettings.VersionBrowseMode;
        viewModel.BestLevelFilter = "level_17";
        viewModel.BestVersionFilter = "DDR WORLD";
        viewModel.BestGoalFilter = "AA+";

        Assert.True(viewModel.SaveUserSettings());
        Assert.Equal(UserSettings.DarkTheme, viewModel.AppliedTheme);
        Assert.Equal(scoreHashBefore, SHA256.HashData(File.ReadAllBytes(fixture.ScorePath)));

        var restartedViewModel = new MainViewModel(
            new ScoreViewerRepository(),
            defaultDatabasePaths: ConfiguredPaths(fixture),
            userSettingsStore: store);
        restartedViewModel.RestoreUserSettings();

        Assert.False(restartedViewModel.StartMonitoringOnLaunch);
        Assert.False(restartedViewModel.NotifyUnresolvedResults);
        Assert.Equal(UserSettings.DoublePlayStyle, restartedViewModel.DefaultPlayStyle);
        Assert.Equal(UserSettings.BestStartupPage, restartedViewModel.StartupPage);
        Assert.Equal(UserSettings.EnglishLanguage, restartedViewModel.Language);
        Assert.Equal(UserSettings.DarkTheme, restartedViewModel.Theme);
        Assert.Equal(UserSettings.VersionBrowseMode, restartedViewModel.BestBrowseMode);
        Assert.Equal("level_17", restartedViewModel.BestLevelFilter);
        Assert.Equal("DDR WORLD", restartedViewModel.BestVersionFilter);
        Assert.Equal("AA+", restartedViewModel.BestGoalFilter);
        Assert.False(restartedViewModel.IsAutomaticMonitoringEnabled);
    }

    [Fact]
    public void Editing_any_saved_setting_marks_the_draft_as_unsaved()
    {
        var store = new MemoryUserSettingsStore(UserSettings.Defaults);
        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: store);
        viewModel.RestoreUserSettings();

        Assert.True(viewModel.SaveUserSettings());
        Assert.Equal("設定を保存しました。", viewModel.SettingsStatusMessage);

        viewModel.StartMonitoringOnLaunch = false;
        Assert.Equal("変更内容は保存時に反映されます", viewModel.SettingsStatusMessage);
        Assert.True(viewModel.SaveUserSettings());

        viewModel.NotifyUnresolvedResults = false;
        Assert.Equal("変更内容は保存時に反映されます", viewModel.SettingsStatusMessage);
        Assert.True(viewModel.SaveUserSettings());

        viewModel.DefaultPlayStyle = UserSettings.DoublePlayStyle;
        Assert.Equal("変更内容は保存時に反映されます", viewModel.SettingsStatusMessage);
        Assert.True(viewModel.SaveUserSettings());

        viewModel.StartupPage = UserSettings.HistoryStartupPage;
        Assert.Equal("変更内容は保存時に反映されます", viewModel.SettingsStatusMessage);

        viewModel.Theme = UserSettings.LightTheme;
        Assert.Equal("変更内容は保存時に反映されます", viewModel.SettingsStatusMessage);
    }

    [Fact]
    public void Browse_state_save_failure_is_reported_without_blocking_selection()
    {
        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: new ThrowingUserSettingsStore());

        viewModel.BestBrowseMode = UserSettings.VersionBrowseMode;

        Assert.Equal(UserSettings.VersionBrowseMode, viewModel.BestBrowseMode);
        Assert.Contains("settings write failed", viewModel.SettingsStatusMessage);
    }

    [Fact]
    public void Theme_save_failure_keeps_the_previously_applied_theme()
    {
        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: new ThrowingUserSettingsStore());
        viewModel.RestoreUserSettings();
        viewModel.Theme = UserSettings.DarkTheme;

        Assert.Equal(UserSettings.DefaultTheme, viewModel.AppliedTheme);
        Assert.False(viewModel.SaveUserSettings());
        Assert.Equal(UserSettings.DefaultTheme, viewModel.AppliedTheme);
    }

    [Fact]
    public void Reset_returns_draft_values_to_defaults_without_saving_them()
    {
        var saved = new UserSettings(
            StartMonitoringOnLaunch: false,
            NotifyUnresolvedResults: false,
            DefaultPlayStyle: UserSettings.DoublePlayStyle,
            StartupPage: UserSettings.HistoryStartupPage,
            BestBrowseMode: UserSettings.VersionBrowseMode,
            BestLevel: "level_17",
            BestVersion: "DDR WORLD");
        var store = new MemoryUserSettingsStore(saved);
        var viewModel = new MainViewModel(
            new ScoreViewerRepository(),
            userSettingsStore: store);
        viewModel.RestoreUserSettings();

        viewModel.ResetUserSettings();

        AssertVisibleDefaults(viewModel);
        Assert.Equal(saved.BestBrowseMode, viewModel.BestBrowseMode);
        Assert.Equal(saved.BestLevel, viewModel.BestLevelFilter);
        Assert.Equal(saved.BestVersion, viewModel.BestVersionFilter);
        Assert.Equal(saved.BestGoal, viewModel.BestGoalFilter);
        Assert.Equal(saved, store.StoredSettings);

        Assert.True(viewModel.SaveUserSettings());
        Assert.Equal(saved.BestBrowseMode, store.StoredSettings?.BestBrowseMode);
        Assert.Equal(saved.BestLevel, store.StoredSettings?.BestLevel);
        Assert.Equal(saved.BestVersion, store.StoredSettings?.BestVersion);
        Assert.Equal(saved.BestGoal, store.StoredSettings?.BestGoal);
    }

    private static void AssertDefaults(MainViewModel viewModel)
    {
        AssertVisibleDefaults(viewModel);
        Assert.Equal(UserSettings.LevelBrowseMode, viewModel.BestBrowseMode);
        Assert.Equal(UserSettings.DefaultBestLevel, viewModel.BestLevelFilter);
        Assert.Equal(UserSettings.DefaultBestVersion, viewModel.BestVersionFilter);
        Assert.Equal(UserSettings.DefaultBestGoal, viewModel.BestGoalFilter);
    }

    private static void AssertVisibleDefaults(MainViewModel viewModel)
    {
        Assert.True(viewModel.StartMonitoringOnLaunch);
        Assert.True(viewModel.NotifyUnresolvedResults);
        Assert.Equal(UserSettings.SinglePlayStyle, viewModel.DefaultPlayStyle);
        Assert.Equal(UserSettings.HomeStartupPage, viewModel.StartupPage);
        Assert.Equal(UserSettings.DefaultTheme, viewModel.Theme);
    }

    private static ViewerDatabasePaths ConfiguredPaths(DatabaseFixture fixture) =>
        new(
            ViewerDatabaseEnvironment.Development,
            fixture.DirectoryPath,
            fixture.MasterPath,
            fixture.CatalogPath,
            fixture.ScorePath,
            null,
            fixture.DirectoryPath,
            Path.Combine(fixture.DirectoryPath, "logs"),
            Path.Combine(fixture.DirectoryPath, "viewer-paths.json"));
}

internal sealed class MemoryUserSettingsStore(UserSettings? settings) : IUserSettingsStore
{
    public UserSettings? StoredSettings { get; private set; } = settings;

    public UserSettings? Load() => StoredSettings;

    public void Save(UserSettings settings) => StoredSettings = settings;
}

internal sealed class ThrowingUserSettingsStore : IUserSettingsStore
{
    public UserSettings? Load() => throw new IOException("settings read failed");

    public void Save(UserSettings settings) => throw new IOException("settings write failed");
}
