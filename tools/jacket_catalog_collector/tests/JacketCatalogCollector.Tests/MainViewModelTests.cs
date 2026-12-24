namespace JacketCatalogCollector.Tests;

public sealed class MainViewModelTests
{
    [Fact]
    public async Task UnregisteredReviewGuardsAliasTargetThenRegistersAndContinues()
    {
        using var database = new TestDatabase(master: true, catalog: true);
        var service = new RegistryReviewMasterService();
        var model = new MainViewModel(service, new StubProjectionService(Projection()), databasePaths: database.Paths);
        await model.UpdateMasterAsync();
        Assert.Equal("未登録曲の確認待ち", model.StatusTitle);
        Assert.True(model.HasUnregisteredSongs);
        Assert.Equal(1, model.UnregisteredSongs[0].SelectedMode);
        var alias = model.UnregisteredSongs[1];
        Assert.Equal(0, alias.SelectedMode);
        Assert.False(model.CanRegisterUnregisteredSongs);
        await Assert.ThrowsAsync<InvalidOperationException>(() => model.RegisterUnregisteredSongsAsync());
        alias.SelectedMode = 2;
        Assert.False(model.CanRegisterUnregisteredSongs);
        Assert.Equal("song_0000000000000001", alias.AliasTargets[0].SongId);
        Assert.Equal(2, alias.AliasTargets.Length);
        alias.SelectedTarget = alias.AliasTargets[1];
        Assert.True(model.CanRegisterUnregisteredSongs);
        await model.RegisterUnregisteredSongsAsync();
        Assert.False(model.HasUnregisteredSongs);
        Assert.Equal(2, service.Updates);
        Assert.Equal("new", service.Decisions![0].Mode);
        Assert.Equal("alias", service.Decisions[1].Mode);
        Assert.Equal("song_0000000000000002", service.Decisions[1].TargetSongId);
        Assert.Contains("song_identity_registry.json に 2 曲追記", model.LastOperationResultDisplay);
    }

    [Fact]
    public void AliasSearchMatchesSecondaryPresentationsAndSongId()
    {
        var unregistered = new UnregisteredSong(
            "Candidate", "Artist", "song_9999999999999999", "DDR WORLD", "DDR WORLD", "150", "",
            ["未掲載"], false, false, [], null, "hint");
        var multiPresentation = new RegistrySong(
            "song_0000000000000010",
            [
                new RegistryPresentation("Primary Title", "Primary Artist"),
                new RegistryPresentation("Secondary Alias Title", "Alternate Composer"),
            ]);
        var other = new RegistrySong(
            "song_0000000000000020",
            [new RegistryPresentation("Unrelated Song", "Other Artist")]);

        var row = new UnregisteredSongReviewRow(unregistered, [multiPresentation, other]);

        row.AliasSearch = "Secondary Alias";
        Assert.Equal(["song_0000000000000010"], row.AliasTargets.Select(s => s.SongId).ToArray());

        row.AliasSearch = "alternate composer";
        Assert.Equal(["song_0000000000000010"], row.AliasTargets.Select(s => s.SongId).ToArray());

        row.AliasSearch = "0000000000000010";
        Assert.Equal(["song_0000000000000010"], row.AliasTargets.Select(s => s.SongId).ToArray());
    }

    [Fact]
    public async Task CancelUnregisteredReviewDoesNotRegisterOrChangeFiles()
    {
        using var database = new TestDatabase(master: true, catalog: true);
        var original = File.ReadAllBytes(database.Paths.MasterPath);
        var service = new RegistryReviewMasterService();
        var model = new MainViewModel(service, new StubProjectionService(Projection()), databasePaths: database.Paths);
        await model.UpdateMasterAsync();
        model.CancelUnregisteredReview();
        Assert.False(model.HasUnregisteredSongs);
        Assert.False(model.CanRegisterUnregisteredSongs);
        Assert.Null(service.Decisions);
        Assert.Equal(original, File.ReadAllBytes(database.Paths.MasterPath));
    }

    [Fact]
    public async Task FailedBuildAfterRegistrationClearsStaleDecisionsAndReportsRegisteredCountOnRetry()
    {
        using var database = new TestDatabase(master: true, catalog: true);
        var service = new RegistryReviewMasterService { FailAfterRegistration = true };
        var model = new MainViewModel(service, new StubProjectionService(Projection()), databasePaths: database.Paths);
        await model.UpdateMasterAsync();
        model.UnregisteredSongs[1].SelectedMode = 1;
        await Assert.ThrowsAsync<RegistryUpdatedException>(() => model.RegisterUnregisteredSongsAsync());
        Assert.False(model.HasUnregisteredSongs);
        Assert.Contains("2 曲追記済み", model.StatusMessage);
        service.FailAfterRegistration = false;
        await model.UpdateMasterAsync();
        Assert.Contains("song_identity_registry.json に 2 曲追記", model.LastOperationResultDisplay);
    }

    private sealed class RegistryReviewMasterService : IMasterUpdateService
    {
        public int Updates;
        public RegistryDecision[]? Decisions;
        public bool FailAfterRegistration;
        public Task<MasterSummary> InspectAsync(string path, CancellationToken token) =>
            Task.FromResult(new MasterSummary("v", "h", 1, 1, 1));
        public Task<MasterUpdateResult> UpdateAsync(string path, CancellationToken token)
        {
            Updates++;
            if (Decisions is not null && FailAfterRegistration)
                throw new RegistryUpdatedException(Decisions.Length, new IOException("build failed"));
            return Task.FromResult(Decisions is null
                ? new MasterUpdateResult(null, null!, MasterUpdateServiceTests.ReviewReport())
                : new MasterUpdateResult(null, new MasterSummary("v2", "h2", 2, 2, 2)));
        }
        public Task RegisterAsync(RegistryDecision[] decisions, CancellationToken token)
        {
            Decisions = decisions;
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData("master")]
    [InlineData("official")]
    [InlineData("collection")]
    [InlineData("review")]
    [InlineData("deletion")]
    public async Task InputOperationsInvalidateReleaseEvenWhenTheReloadedProjectionMatches(string operation)
    {
        using var database = new TestDatabase(master: true, catalog: true);
        var projection = ReleaseVerificationTests.Projection(database.Paths);
        var official = new OfficialJacketSnapshotMetadata(
            "snapshot", "2026-07-18T03:04:05+00:00", 1, 1, database.Paths.DdrWorldSnapshotRootPath);
        var runner = new StubProcessRunner((request, _) =>
            Task.FromResult(ReleaseVerificationTests.Receipt(request, database.Paths)));
        var capture = new WindowCaptureViewModel(new EmptyWindowEnumerator(), new WindowCaptureCoordinator(
            new EmptyWindowEnumerator(), new UnsupportedCaptureFactory(), new ImmediateCaptureDispatcher()));
        await using var observation = new JacketObservationViewModel(capture, new JacketObservationSession(
            new JacketObservationDetector(), new NoopCheckpointStore(), new NoopArtifactPublisher(),
            new NoopCatalogAdapter()), new ImmediateCaptureDispatcher());
        var model = new MainViewModel(new StubMasterUpdateService(), new StubProjectionService(projection),
            new StubReviewWorkflowService(), observation: observation, databasePaths: database.Paths,
            officialJacketSnapshotService: new StubOfficialJacketSnapshotService(official),
            referenceDeletionService: new StubReferenceDeletionService(),
            releaseVerificationService: new ReleaseVerificationService(runner, database.Paths));
        await model.LoadProjectionAsync();
        await model.VerifyReleaseAsync();
        Assert.Equal(ReleaseVerificationState.Passed, model.ReleaseState);

        switch (operation)
        {
            case "master": await model.UpdateMasterAsync(); break;
            case "official": await model.UpdateOfficialSnapshotAsync(); break;
            case "collection": await model.FinalizeObservationSessionAsync(); break;
            case "review":
                model.SelectedReference = Assert.Single(projection.ReviewReferences);
                await model.ApplyReviewAsync("reject");
                break;
            case "deletion":
                model.SelectedCollectionSong = Assert.Single(projection.Songs);
                model.SelectedCollectionReference = Assert.Single(model.CollectionReferenceDetails);
                await model.DeleteSelectedCollectionReferenceAsync();
                break;
        }

        Assert.Equal(ReleaseVerificationState.NotRun, model.ReleaseState);
        Assert.Equal("待機", model.ReleaseRailStatus);
        Assert.Contains("再検証", model.ReleaseNotice);
        Assert.All(model.ReleaseStages, stage => Assert.Equal(ReleaseVerificationState.NotRun, stage.State));
    }

    [Fact]
    public async Task AiEvaluationLeavesImportedAndInMemoryDraftsAndBlocksConflictingActions()
    {
        using var database = new TestDatabase();
        var projection = AiProjection();
        var store = new StubManualReviewDraftStore();
        var import = new StubManualReviewXlsxImportService(new ManualReviewXlsxImportResult
        {
            Metadata = [],
            Drafts =
            [
                new ManualReviewDraft
                {
                    ObservationId = "observation-confirmed",
                    Status = "confirmed",
                    TruthSongId = "song-2",
                    Notes = "XLSX",
                },
            ],
        });
        var runner = new AiProcessRunner();
        var vm = AiViewModel(database, projection, store, new StubReviewWorkflowService(), runner, "mock-key", import);
        await vm.LoadProjectionAsync();
        Assert.True(await vm.ImportManualReviewXlsxAsync("fixture.xlsx"));
        var edited = vm.ManualReviewRows.Single(row => row.ObservationId == "observation-hold");
        edited.Notes = "unsaved note";
        var saveCalls = store.SaveCalls;

        var evaluation = vm.EvaluateAiReviewAsync();
        Assert.True(vm.IsBusy);
        Assert.False(vm.CanUseManualReviewActions);
        Assert.False(vm.CanUpdateMaster);
        Assert.False(vm.CanStartCollection);
        Assert.False(await vm.ApplyDraftsAsync());
        Assert.False(await vm.SaveDraftsAsync());
        runner.Result.SetResult(new ProcessResult(0, AiDocument(projection, AiGateResults()), ""));
        await evaluation;

        var gate = Assert.Single(vm.AiGateRows);
        Assert.Equal("observation-unreviewed", gate.Draft.ObservationId);
        Assert.False(gate.IsSelected);
        Assert.Null(gate.Draft.TruthSongId);
        Assert.False(vm.CanApplyAiGateRows);
        Assert.Contains(edited, vm.AiTriageRows);
        Assert.Same(edited, vm.ManualReviewRows.Single(row => row.ObservationId == edited.ObservationId));
        Assert.Equal("unsaved note", edited.Notes);
        Assert.Equal("song-2", store.Drafts["observation-confirmed"].TruthSongId);
        Assert.Equal("XLSX", store.Drafts["observation-confirmed"].Notes);
        Assert.Equal(saveCalls, store.SaveCalls);
        var request = Assert.Single(runner.Requests);
        Assert.Contains("tools.jacket_catalog_collector.ai_review_suggestions", request.Arguments);
        Assert.DoesNotContain(request.Arguments, item => item.Contains("mock-key", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SelectedAiRowsUseSingleBatchAndKeepOtherDrafts(bool conflict)
    {
        using var database = new TestDatabase();
        var projection = AiProjection();
        var store = new StubManualReviewDraftStore(
        [
            new ManualReviewDraft
            {
                ObservationId = "observation-confirmed",
                Status = "hold",
                Notes = "saved",
            },
        ]);
        var workflow = new StubReviewWorkflowService(
            conflict ? new InvalidOperationException("revision conflict for visible-hold") : null);
        var runner = new AiProcessRunner();
        File.WriteAllText(Path.Combine(database.Root, "ai-review-suggestions.v1.json"),
            AiDocument(projection, AiGateResults()));
        var vm = AiViewModel(database, projection, store, workflow, runner, " ");
        await vm.LoadProjectionAsync();
        Assert.False(vm.CanEvaluateAiReview);
        Assert.Contains("GEMINI_API_KEY", vm.AiKeyNotice);
        Assert.True(vm.CanUseManualReviewActions);
        await vm.EvaluateAiReviewAsync();
        Assert.Empty(runner.Requests);

        var gates = vm.AiGateRows.ToArray();
        Assert.Equal(2, gates.Length);
        Assert.All(gates, row => Assert.False(row.IsSelected));
        Assert.False(await vm.ApplyAiGateRowsAsync(gates, CancellationToken.None));
        foreach (var gate in gates)
        {
            gate.IsSelected = true;
        }
        gates[0].Song = projection.Songs.Single(song => song.SongId == "song-2");
        var unrelated = vm.ManualReviewRows.Single(row => row.ObservationId == "observation-rejected");
        unrelated.Notes = "pending manual edit";
        if (conflict)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => vm.ApplyAiGateRowsAsync(gates, CancellationToken.None));
            Assert.Contains("ロールバック", vm.StatusTitle);
            Assert.Equal(3, store.Drafts.Count);
            Assert.Contains(gates[0].Draft.ObservationId, store.Drafts.Keys);
            Assert.Contains(gates[1].Draft.ObservationId, store.Drafts.Keys);
        }
        else
        {
            Assert.True(await vm.ApplyAiGateRowsAsync(gates, CancellationToken.None));
            Assert.Single(store.Drafts);
            Assert.Same(unrelated, vm.ManualReviewRows.Single(row => row.ObservationId == unrelated.ObservationId));
            Assert.Equal("pending manual edit", unrelated.Notes);
        }
        Assert.Equal("saved", store.Drafts["observation-confirmed"].Notes);
        Assert.Equal(1, workflow.BatchCalls);
        Assert.Equal(2, workflow.Mutations.Count);
        Assert.All(workflow.Mutations, mutation => Assert.Equal("manual_confirm", mutation.Action));
        Assert.Equal("song-2", workflow.Mutations[0].SongId);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(105)]
    public async Task AiFileLoadsGatePassedRowFromUncollectedFallback(int songCount)
    {
        using var database = new TestDatabase();
        var projection = ProjectionWithVisibilityStates();
        var reference = projection.ReviewReferences[0];
        projection.ReviewReferences.RemoveAll(item => item != reference);
        projection.Songs.RemoveAll(song => song.CoverageStatus == "uncollected");
        var ids = Enumerable.Range(0, songCount).Select(index => $"fallback-{index:000}").ToArray();
        var uncollectedIds = ids.Reverse().Concat(
            ["song-alpha", "!\ue000", "!\U00010000", "", " \u2003", "\u001c", AiReviewSuggestion.None]);
        projection.Songs.AddRange(uncollectedIds.Select(id => new ProjectionSong
        {
            SongId = id, Title = "Uncollected", Artist = "Artist", MasterVersion = "master-v1",
            CoverageStatus = "uncollected", ReferenceCount = "0", Reason = "", Aliases = [],
        }));
        string[] expected = ["!\U00010000", "!\ue000", .. ids, "song-alpha"];
        var songs = projection.Songs.ToDictionary(song => song.SongId, StringComparer.Ordinal);
        Assert.Equal(expected.Take(100), AiReviewSuggestions.CandidateIds(reference, songs));

        var winner = expected[Math.Min(expected.Length, 100) - 1];
        var row = AiGateResults()[0] with { Choice = [new(winner, 0.98), new(AiReviewSuggestion.None, 0.02)] };
        File.WriteAllText(Path.Combine(database.Root, "ai-review-suggestions.v1.json"), AiDocument(projection, [row]));
        var vm = AiViewModel(database, projection, new StubManualReviewDraftStore(),
            new StubReviewWorkflowService(), new AiProcessRunner(), null);
        await vm.LoadProjectionAsync();

        var gate = Assert.Single(vm.AiGateRows);
        Assert.Equal(row.ObservationId, gate.Draft.ObservationId);
        Assert.Equal(winner, gate.Song.SongId);
        Assert.Empty(vm.AiTriageRows);
    }

    [Fact]
    public async Task AiFileLoadsNoCandidatesRowIntoTriage()
    {
        using var database = new TestDatabase();
        var projection = ProjectionWithVisibilityStates();
        projection.Songs.RemoveAll(song => song.CoverageStatus == "uncollected");
        var row = new AiReviewSuggestion("observation-unreviewed", "visible-unreviewed", 0,
            "unavailable", "no_candidates", [], null, null);
        File.WriteAllText(Path.Combine(database.Root, "ai-review-suggestions.v1.json"), AiDocument(projection, [row]));
        var vm = AiViewModel(database, projection, new StubManualReviewDraftStore(),
            new StubReviewWorkflowService(), new AiProcessRunner(), null);
        await vm.LoadProjectionAsync();

        Assert.Empty(vm.AiGateRows);
        var triage = Assert.Single(vm.AiTriageRows, draft => draft.ObservationId == row.ObservationId);
        Assert.Equal("照合候補なし", triage.AiTriageStatus);
        Assert.Empty(triage.AiCandidates);
    }

    [Fact]
    public async Task AiFileRejectsMalformedDocumentAndExcludesStaleRevisionAndOutsidePool()
    {
        using var database = new TestDatabase();
        var projection = AiProjection();
        var songs = projection.Songs.ToDictionary(song => song.SongId, StringComparer.Ordinal);
        Assert.Equal(["song-1"], AiReviewSuggestions.CandidateIds(projection.ReviewReferences[0], songs));
        var file = Path.Combine(database.Root, "ai-review-suggestions.v1.json");
        var store = new StubManualReviewDraftStore();
        var vm = AiViewModel(database, projection, store, new StubReviewWorkflowService(), new AiProcessRunner(), null);
        var rows = AiGateResults();
        rows[0] = rows[0] with { Revision = 2 };
        rows[1] = rows[1] with { Choice = [new("song-2", 0.98), new(AiReviewSuggestion.None, 0.02)] };
        rows[2] = rows[2] with { ReferenceId = "other-reference" };
        File.WriteAllText(file, AiDocument(projection, rows));
        await vm.LoadProjectionAsync();
        Assert.Empty(vm.AiGateRows);
        Assert.Equal(4, vm.AiTriageRows.Count);
        Assert.All(vm.AiTriageRows.SelectMany(row => row.AiCandidates),
            candidate => Assert.Null(candidate.Probability));

        File.WriteAllText(file, "{ malformed json");
        await vm.LoadProjectionAsync();
        Assert.Contains("AI 補助 JSON", vm.AiReviewNotice);
        Assert.True(vm.CanUseManualReviewActions);
        Assert.Empty(vm.AiGateRows);

        File.WriteAllText(file, AiDocument(projection, AiGateResults()).Replace("master-v1", "other-master"));
        await vm.LoadProjectionAsync();
        Assert.Contains("入力世代", vm.AiReviewNotice);
        Assert.Empty(vm.AiGateRows);
    }

    private static MainViewModel AiViewModel(
        TestDatabase database, ReviewProjection projection, StubManualReviewDraftStore store,
        StubReviewWorkflowService workflow, AiProcessRunner runner, string? key,
        StubManualReviewXlsxImportService? import = null)
    {
        var original = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        Environment.SetEnvironmentVariable("GEMINI_API_KEY", key);
        try
        {
            var xlsx = new ProjectionService(runner, new ProjectionJsonLoader(), database.Root);
            return new MainViewModel(
                new StubMasterUpdateService(), new StubProjectionService(projection), workflow,
                databasePaths: database.Paths, manualReviewDraftStore: store,
                manualReviewXlsxImportService: import is null ? xlsx : import, manualReviewXlsxExportService: xlsx,
                aiReviewSuggestions: new AiReviewSuggestions(database.Root, database.Root, runner));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GEMINI_API_KEY", original);
        }
    }

    private static ReviewProjection AiProjection()
    {
        var projection = ProjectionWithVisibilityStates();
        foreach (var reference in projection.ReviewReferences.Where(row => row.StoredStatus is "needs_review" or "unresolved"))
        {
            reference.CandidateEvaluation.Candidates.Add(new CandidateEvaluationSong
            {
                SongId = "song-1",
                Title = "Alpha",
                Artist = "Artist A",
            });
        }
        return projection;
    }

    private static AiReviewSuggestion[] AiGateResults() =>
        new[] { "unreviewed", "hold", "confirmed" }.Select(id => new AiReviewSuggestion(
            $"observation-{id}", $"visible-{id}", 0, "gate_passed", null,
            [new("song-1", 0.98), new(AiReviewSuggestion.None, 0.02)], 0.96, 0.82)).ToArray();

    private static string AiDocument(ReviewProjection projection, AiReviewSuggestion[] rows) =>
        System.Text.Json.JsonSerializer.Serialize(new AiReviewDocument(
            1, "gemini-decision-1", projection.Master.MasterVersion, projection.Master.SourceHash,
            projection.Catalog.CatalogIdentity, projection.Catalog.CreatedAt, [.. rows]),
            new System.Text.Json.JsonSerializerOptions
            {
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower,
            });

    private sealed class AiProcessRunner : IProcessRunner
    {
        public List<ProcessRequest> Requests { get; } = [];
        public TaskCompletionSource<ProcessResult> Result { get; } = new();

        public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Result.Task;
        }
    }

    [Fact]
    public async Task UserFacingProjectionDisplaysTimestampCoverageAndJapaneseLabels()
    {
        const string generatedAt = "2026-07-19T01:00:00+00:00";
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(generatedAt: generatedAt),
            new StubProjectionService(Projection()));

        await viewModel.LoadProjectionAsync();

        var expectedTimestamp = DateTimeOffset.Parse(generatedAt)
            .ToLocalTime()
            .ToString("yyyy/MM/dd HH:mm:ss");
        Assert.Equal(expectedTimestamp, viewModel.MasterUpdatedAtLongDisplay);
        Assert.Equal($"曲情報: {expectedTimestamp[..^3]} 更新", viewModel.MasterHeaderDisplay);
        Assert.Equal("ジャケット情報: v1", viewModel.CatalogHeaderDisplay);
        Assert.Equal("利用可能", viewModel.OperationStateDisplay);
        Assert.Equal("0 / 2 曲", viewModel.CatalogCoverageDisplay);
        Assert.Equal("1", viewModel.ReviewPendingSongCountDisplay);
        Assert.Equal("1 件", viewModel.ReviewPendingCountDisplay);
        Assert.Contains("収集済み: 0 / レビュー待ち: 1 / 未収集: 1 / 曲未特定: 0",
            viewModel.CollectionSummaryDisplay,
            StringComparison.Ordinal);
        Assert.Equal("レビュー待ち", viewModel.Songs[0].CoverageStatusDisplay);
        Assert.Equal("不明: opaque reason", viewModel.Songs[0].ReasonDisplay);
    }

    [Fact]
    public async Task CollectionStatusShowsRegisteredReferenceDetailsForSelectedSong()
    {
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            new StubProjectionService(ProjectionWithVisibilityStates()));

        await viewModel.LoadProjectionAsync();
        viewModel.SelectedCollectionSong = Assert.Single(
            viewModel.Songs,
            song => song.SongId == "song-1");

        Assert.Equal(4, viewModel.CollectionReferenceDetails.Count);
        Assert.Contains(
            viewModel.CollectionReferenceDetails,
            reference => reference.ReferenceId == "hidden-manual");
        Assert.NotNull(viewModel.SelectedCollectionReference);
        Assert.Contains("Alpha", viewModel.SelectedCollectionSongDisplay,
            StringComparison.Ordinal);
        Assert.Contains("登録ジャケット 4件", viewModel.SelectedCollectionSongDisplay,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeleteSelectedCollectionReferenceUsesRevisionAndReloadsProjection()
    {
        var projection = ProjectionWithVisibilityStates();
        var deletion = new StubReferenceDeletionService();
        var projectionService = new RecordingProjectionService(projection);
        using var database = new TestDatabase(catalog: true);
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            projectionService,
            databasePaths: database.Paths,
            referenceDeletionService: deletion);

        await viewModel.LoadProjectionAsync();
        viewModel.SelectedCollectionSong = Assert.Single(
            viewModel.Songs,
            song => song.SongId == "song-1");
        viewModel.SelectedCollectionReference = Assert.Single(
            viewModel.CollectionReferenceDetails,
            reference => reference.ReferenceId == "hidden-manual");

        await viewModel.DeleteSelectedCollectionReferenceAsync();

        Assert.Equal(
            ("hidden-manual", 0, "manual_confirmed", "song-1"),
            deletion.Request);
        Assert.Equal(2, projectionService.Loads.Count);
        Assert.Equal("登録ジャケット削除完了", viewModel.StatusTitle);
        Assert.Contains("元画像・観測artifactは削除していません", viewModel.StatusMessage,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OfficialSnapshotMetadataAndUpdateAreDisplayedWithoutTouchingProjection(bool fullRefresh)
    {
        const string completedAt = "2026-07-18T03:04:05+00:00";
        var metadata = new OfficialJacketSnapshotMetadata(
            "internal-run-id",
            completedAt,
            1287,
            1241,
            Path.Combine(Path.GetTempPath(), "ddrworld_music_snapshot"), 0, 1287);
        var official = new StubOfficialJacketSnapshotService(metadata, metadata);
        var projectionService = new RecordingProjectionService(Projection());
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            projectionService,
            officialJacketSnapshotService: official);

        await viewModel.LoadProjectionAsync();

        var expectedTimestamp = DateTimeOffset.Parse(completedAt)
            .ToLocalTime()
            .ToString("yyyy/MM/dd HH:mm:ss");
        Assert.Equal($"公式ジャケット: {expectedTimestamp[..10]}",
            viewModel.OfficialSnapshotHeaderDisplay);
        Assert.Equal(expectedTimestamp, viewModel.OfficialSnapshotUpdatedAtDisplay);
        Assert.Equal("1,287 曲", viewModel.OfficialSnapshotSongCountDisplay);
        Assert.Equal("1,241 画像", viewModel.OfficialSnapshotStoredImageCountDisplay);
        Assert.Equal("data/ddrworld_music_snapshot", viewModel.OfficialSnapshotPathDisplay);
        Assert.Equal("利用可能", viewModel.OfficialSnapshotUserStatusDisplay);
        Assert.True(viewModel.CanUpdateOfficialSnapshot);

        await viewModel.UpdateOfficialSnapshotAsync(fullRefresh: fullRefresh);
        Assert.Equal(fullRefresh, official.FullRefresh);
        Assert.Contains("新規取得 0 画像 / 既存再利用 1,287 画像", viewModel.OfficialSnapshotLastResultDisplay);
        Assert.Contains("新規取得 0 画像 / 既存再利用 1,287 画像", viewModel.StatusMessage);

        Assert.Equal(2, projectionService.Loads.Count);
        Assert.Equal(
            [
                new OfficialJacketSnapshotProgress("pages", 0, null),
                new OfficialJacketSnapshotProgress("pages", 27, 27),
                new OfficialJacketSnapshotProgress("jackets", 1241, 1287),
            ],
            official.Progresses);
        Assert.Contains("公式ジャケット情報を更新しました。",
            viewModel.OfficialSnapshotLastResultDisplay,
            StringComparison.Ordinal);
        Assert.Contains("固定配置先: data/ddrworld_music_snapshot",
            viewModel.OfficialSnapshotLastResultDisplay,
            StringComparison.Ordinal);
        Assert.Equal("利用可能", viewModel.OperationStateDisplay);
        Assert.True(viewModel.CanUpdateOfficialSnapshot);
    }

    [Fact]
    public async Task OfficialSnapshotCancellationKeepsPreviousMetadataAndShowsPreservation()
    {
        var metadata = new OfficialJacketSnapshotMetadata(
            "existing",
            "2026-07-18T03:04:05+00:00",
            1287,
            1241,
            Path.Combine(Path.GetTempPath(), "ddrworld_music_snapshot"));
        var official = new StubOfficialJacketSnapshotService(
            metadata,
            updateException: new OperationCanceledException());
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            new StubProjectionService(Projection()),
            officialJacketSnapshotService: official);
        await viewModel.LoadProjectionAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => viewModel.UpdateOfficialSnapshotAsync());

        Assert.Equal("existing", official.LoadedMetadata?.SnapshotId);
        Assert.Equal("1,287 曲", viewModel.OfficialSnapshotSongCountDisplay);
        Assert.Contains("既存の公式ジャケット情報は維持されています。",
            viewModel.OfficialSnapshotLastResultDisplay,
            StringComparison.Ordinal);
        Assert.Equal("利用可能", viewModel.OfficialSnapshotUserStatusDisplay);
        Assert.Equal("利用可能", viewModel.OperationStateDisplay);
    }

    [Fact]
    public async Task OfficialSnapshotFailureKeepsPreviousMetadataAndShowsFailureState()
    {
        var metadata = new OfficialJacketSnapshotMetadata(
            "existing",
            "2026-07-18T03:04:05+00:00",
            1287,
            1241,
            Path.Combine(Path.GetTempPath(), "ddrworld_music_snapshot"));
        var official = new StubOfficialJacketSnapshotService(
            metadata,
            updateException: new OfficialJacketSnapshotUpdateException(
                "公式ジャケット情報の取得に失敗しました（ページ取得）。理由: network。",
                "ページ取得"));
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            new StubProjectionService(Projection()),
            officialJacketSnapshotService: official);
        await viewModel.LoadProjectionAsync();

        await Assert.ThrowsAsync<OfficialJacketSnapshotUpdateException>(
            () => viewModel.UpdateOfficialSnapshotAsync());

        Assert.Equal("existing", official.LoadedMetadata?.SnapshotId);
        Assert.Equal("1,287 曲", viewModel.OfficialSnapshotSongCountDisplay);
        Assert.Equal("更新に失敗しました。", viewModel.OfficialSnapshotUserStatusDisplay);
        Assert.Contains("ページ取得", viewModel.OfficialSnapshotLastResultDisplay,
            StringComparison.Ordinal);
        Assert.Contains("既存の公式ジャケット情報は維持されています。",
            viewModel.OfficialSnapshotLastResultDisplay,
            StringComparison.Ordinal);
        Assert.Equal("更新失敗", viewModel.OperationStateDisplay);
    }

    [Theory]
    [InlineData("all", "すべて")]
    [InlineData("referenced", "収集済み")]
    [InlineData("needs_review", "レビュー待ち")]
    [InlineData("uncollected", "未収集")]
    [InlineData("unresolved", "曲未特定")]
    [InlineData("orphaned", "曲情報に存在しないデータ")]
    [InlineData("future_status", "不明: future_status")]
    public void CoverageStatusLabelsHaveUnknownFallback(string value, string expected) =>
        Assert.Equal(expected, CollectionDisplayLabels.Status(value));

    [Theory]
    [InlineData("observation_artifact_mismatch", "取得画面またはartifact不一致")]
    [InlineData("missing_title_or_artist", "曲名を特定できない")]
    [InlineData("duplicate_identity", "重複または既登録")]
    [InlineData("feature_extraction_failed", "画像・artifact欠損")]
    [InlineData("master_version_changed", "曲情報、ジャケット情報、checkpointの更新差異")]
    [InlineData("future_reason", "不明: future_reason")]
    public void CollectionReasonLabelsHaveUnknownFallback(string value, string expected) =>
        Assert.Equal(expected, CollectionDisplayLabels.Reason(value));

    [Fact]
    public async Task MasterUpdateFailureKeepsExistingProjectionAndUsesShortResult()
    {
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(
                updateException: new IOException("build failed"),
                generatedAt: "2026-07-19T01:00:00+00:00"),
            new StubProjectionService(Projection()));
        await viewModel.LoadProjectionAsync();

        await Assert.ThrowsAsync<IOException>(() => viewModel.UpdateMasterAsync());

        Assert.Equal(2, viewModel.Songs.Count);
        Assert.Equal("更新失敗", viewModel.OperationStateDisplay);
        Assert.Equal("更新に失敗しました。", viewModel.MasterUserStatusDisplay);
        Assert.Equal("曲情報を更新できませんでした。ログを確認してください。",
            viewModel.LastOperationResultDisplay);
    }

    [Fact]
    public async Task LoadsProjectionAndUsesOneStatusReasonSetForBothLists()
    {
        var projection = Projection();
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            new StubProjectionService(projection));

        await viewModel.LoadProjectionAsync();

        Assert.Equal("master-v1", viewModel.MasterVersion);
        Assert.Equal(2, viewModel.Songs.Count);
        Assert.Single(viewModel.ReviewReferences);
        Assert.Contains("opaque reason", viewModel.ReasonOptions);
        Assert.Contains("ambiguous", viewModel.CandidateClassificationOptions);

        viewModel.SelectedCoverageStatus = "needs_review";
        Assert.Single(viewModel.Songs);
        Assert.Single(viewModel.ReviewReferences);

        viewModel.SelectedReason = "opaque reason";
        Assert.Single(viewModel.Songs);
        Assert.Single(viewModel.ReviewReferences);

        viewModel.SelectedCandidateClassification = "exact_unique";
        Assert.Empty(viewModel.ReviewReferences);
    }

    [Fact]
    public async Task MissingMasterKeepsStartupReadOnlyAndDoesNotCreateCatalog()
    {
        using var database = new TestDatabase();
        var catalog = new StubCatalogInitializationService(database.Paths.CatalogPath);
        var projection = new RecordingProjectionService(Projection());
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            projection,
            databasePaths: database.Paths,
            catalogInitializationService: catalog);

        await viewModel.InitializeDatabasesAsync();

        Assert.Equal("曲情報がありません", viewModel.StatusTitle);
        Assert.Equal("未選択", viewModel.MasterVersion);
        Assert.Equal("未作成", viewModel.OperationStateDisplay);
        Assert.Empty(projection.Loads);
        Assert.Equal(0, catalog.Calls);
    }

    [Fact]
    public async Task ValidMasterCreatesMissingCatalogAndLoadsFixedProjection()
    {
        using var database = new TestDatabase(master: true);
        var catalog = new StubCatalogInitializationService(database.Paths.CatalogPath);
        var master = new StubMasterUpdateService();
        var projection = new RecordingProjectionService(Projection());
        var viewModel = new MainViewModel(
            master,
            projection,
            databasePaths: database.Paths,
            catalogInitializationService: catalog);

        await viewModel.InitializeDatabasesAsync();

        Assert.Equal("読込完了", viewModel.StatusTitle);
        Assert.Equal((database.Paths.MasterPath, database.Paths.CatalogPath), projection.Loads[0]);
        Assert.Equal(1, catalog.Calls);
        Assert.Equal(database.Paths.MasterPath, master.InspectedPaths[0]);
        Assert.True(File.Exists(database.Paths.CatalogPath));
    }

    [Fact]
    public async Task ExistingCatalogIsValidatedAndNeverReplaced()
    {
        using var database = new TestDatabase(master: true, catalog: true);
        var before = File.ReadAllBytes(database.Paths.CatalogPath);
        var catalog = new StubCatalogInitializationService(database.Paths.CatalogPath);
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            new StubProjectionService(Projection()),
            databasePaths: database.Paths,
            catalogInitializationService: catalog);

        await viewModel.InitializeDatabasesAsync();

        Assert.Equal(0, catalog.Calls);
        Assert.Equal(before, File.ReadAllBytes(database.Paths.CatalogPath));
    }

    [Fact]
    public async Task InvalidMasterStopsBeforeCatalogCreationOrProjection()
    {
        using var database = new TestDatabase(master: true);
        var catalog = new StubCatalogInitializationService(database.Paths.CatalogPath);
        var projection = new RecordingProjectionService(Projection());
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(
                inspectException: new InvalidOperationException("master is corrupt")),
            projection,
            databasePaths: database.Paths,
            catalogInitializationService: catalog);

        await viewModel.InitializeDatabasesAsync();

        Assert.Equal("DB初期化/検証失敗", viewModel.StatusTitle);
        Assert.Contains("master is corrupt", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Empty(projection.Loads);
        Assert.Equal(0, catalog.Calls);
    }

    [Fact]
    public async Task InvalidCatalogIsReportedWithoutReplacingExistingBytes()
    {
        using var database = new TestDatabase(master: true, catalog: true);
        var before = File.ReadAllBytes(database.Paths.CatalogPath);
        var projection = new FailingProjectionService(new InvalidOperationException("catalog is corrupt"));
        var catalog = new StubCatalogInitializationService(database.Paths.CatalogPath);
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            projection,
            databasePaths: database.Paths,
            catalogInitializationService: catalog);

        await viewModel.InitializeDatabasesAsync();

        Assert.Equal("DB初期化/検証失敗", viewModel.StatusTitle);
        Assert.Contains("catalog is corrupt", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(database.Paths.CatalogPath));
        Assert.Equal(0, catalog.Calls);
    }

    [Fact]
    public async Task RemovesNewCatalogWhenStrictValidationFails()
    {
        using var database = new TestDatabase(master: true);
        var catalog = new StubCatalogInitializationService(database.Paths.CatalogPath);
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            new FailingProjectionService(new InvalidOperationException("catalog is invalid")),
            databasePaths: database.Paths,
            catalogInitializationService: catalog);

        await viewModel.InitializeDatabasesAsync();

        Assert.Equal("DB初期化/検証失敗", viewModel.StatusTitle);
        Assert.Contains("catalog is invalid", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(1, catalog.Calls);
        Assert.False(File.Exists(database.Paths.CatalogPath));
    }

    [Fact]
    public async Task ReportsMasterSuccessFailureAndCancellationStates()
    {
        using var successDatabase = new TestDatabase(master: true, catalog: true);
        var successMaster = new StubMasterUpdateService();
        var successProjection = new RecordingProjectionService(Projection());
        var success = new MainViewModel(
            successMaster,
            successProjection,
            databasePaths: successDatabase.Paths,
            catalogInitializationService: new StubCatalogInitializationService(
                successDatabase.Paths.CatalogPath));
        await success.UpdateMasterAsync();
        Assert.Equal("master更新完了", success.StatusTitle);
        Assert.Equal(successDatabase.Paths.MasterPath, Assert.Single(successMaster.UpdateTargets));
        Assert.Equal(
            (successDatabase.Paths.MasterPath, successDatabase.Paths.CatalogPath),
            Assert.Single(successProjection.Loads));

        var failure = new MainViewModel(
            new StubMasterUpdateService(new IOException("build failed")),
            new StubProjectionService(Projection()));
        await Assert.ThrowsAsync<IOException>(() => failure.UpdateMasterAsync());
        Assert.Equal("master更新失敗", failure.StatusTitle);

        var canceled = new MainViewModel(
            new StubMasterUpdateService(new OperationCanceledException()),
            new StubProjectionService(Projection()));
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => canceled.UpdateMasterAsync());
        Assert.Equal("master更新取消", canceled.StatusTitle);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MarksProjectionStaleWhenMasterUpdateReloadFailsOrIsCanceled(bool cancel)
    {
        using var database = new TestDatabase(master: true, catalog: true);
        var projectionService = new SequenceProjectionService(
            Projection(),
            cancel ? new OperationCanceledException() : new InvalidOperationException("reload failed"));
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            projectionService,
            databasePaths: database.Paths);

        await viewModel.LoadProjectionAsync();
        viewModel.SelectedCoverageStatus = "needs_review";
        viewModel.SelectedReason = "opaque reason";
        Assert.Equal(database.Paths.MasterPath, viewModel.CurrentMasterPath);
        Assert.Equal(database.Paths.CatalogPath, viewModel.CurrentCatalogPath);

        await Assert.ThrowsAnyAsync<Exception>(() => viewModel.UpdateMasterAsync());

        Assert.Equal(
            cancel ? "master更新後の再読込取消" : "master更新後の再読込失敗",
            viewModel.StatusTitle);
        Assert.Equal("master-v1", viewModel.MasterVersion);
        Assert.Equal(database.Paths.MasterPath, viewModel.CurrentMasterPath);
        Assert.Equal(database.Paths.CatalogPath, viewModel.CurrentCatalogPath);
        Assert.Equal("needs_review", viewModel.SelectedCoverageStatus);
        Assert.Equal("opaque reason", viewModel.SelectedReason);
        Assert.False(viewModel.CanUpdateMaster);
        Assert.True(viewModel.CanReloadAfterWrite);
        Assert.Contains("保存済み・状態の再取得に失敗", viewModel.ProjectionFreshnessDisplay);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClearsPreviouslyDisplayedProjectionWhenNextLoadFailsOrIsCanceled(
        bool cancel)
    {
        var projectionService = new SequenceProjectionService(
            Projection(),
            cancel ? new OperationCanceledException() : new InvalidOperationException("invalid projection"));
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            projectionService);
        await viewModel.LoadProjectionAsync();
        viewModel.SelectedCoverageStatus = "needs_review";
        viewModel.SelectedReason = "opaque reason";

        await Assert.ThrowsAnyAsync<Exception>(
            () => viewModel.LoadProjectionAsync());

        Assert.Equal(cancel ? "読込取消" : "読込失敗", viewModel.StatusTitle);
        Assert.Equal("未選択", viewModel.MasterVersion);
        Assert.Equal("未選択", viewModel.CatalogIdentity);
        Assert.Equal("—", viewModel.CoverageSummary);
        Assert.Empty(viewModel.Songs);
        Assert.Empty(viewModel.ReviewReferences);
        Assert.Equal(["all"], viewModel.ReasonOptions);
        Assert.Equal("all", viewModel.SelectedCoverageStatus);
        Assert.Equal("all", viewModel.SelectedReason);
    }

    [Fact]
    public async Task FinalCollectionSeparatesRetryResultAndKeepsStaleProjectionOnReloadFailure()
    {
        var observationSession = new JacketObservationSession(
            new JacketObservationDetector(),
            new NoopCheckpointStore(),
            new NoopArtifactPublisher(),
            new NoopCatalogAdapter());
        var capture = new WindowCaptureViewModel(
            new EmptyWindowEnumerator(),
            new WindowCaptureCoordinator(
                new EmptyWindowEnumerator(),
                new UnsupportedCaptureFactory(),
                new ImmediateCaptureDispatcher()));
        await using var observation = new JacketObservationViewModel(
            capture,
            observationSession,
            new ImmediateCaptureDispatcher());
        var projection = new SequenceProjectionService(
            Projection(),
            new InvalidOperationException("projection reload failed"));
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            projection,
            observation: observation);

        await viewModel.LoadProjectionAsync();
        await viewModel.FinalizeObservationSessionAsync();

        Assert.Equal("収集終了・projection再読込失敗", viewModel.StatusTitle);
        Assert.Contains("catalog retry:", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("projection再読込: 失敗", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("保存済み: 0", viewModel.CollectionEndResultDisplay, StringComparison.Ordinal);
        Assert.Contains("保留中: 0", viewModel.CollectionEndResultDisplay, StringComparison.Ordinal);
        Assert.Contains("表示の更新に失敗しました", viewModel.CollectionEndResultDisplay,
            StringComparison.Ordinal);
        Assert.DoesNotContain("session=", viewModel.CollectionEndResultDisplay, StringComparison.Ordinal);
        Assert.DoesNotContain("auto-confirm", viewModel.CollectionEndResultDisplay, StringComparison.Ordinal);
        Assert.NotNull(viewModel.CurrentMasterPath);
        Assert.NotNull(viewModel.CurrentCatalogPath);
        Assert.True(viewModel.CanReloadAfterWrite);
        Assert.False(viewModel.CanChangeCollectorData);
    }

    [Fact]
    public async Task AppliesExplicitSongMutationAndReloadsProjection()
    {
        var projection = Projection();
        var workflow = new StubReviewWorkflowService();
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            new StubProjectionService(projection),
            workflow);
        await viewModel.LoadProjectionAsync();
        viewModel.SelectedReference = viewModel.ReviewReferences[0];
        viewModel.SelectedSong = viewModel.SongChoices[1];
        viewModel.ReviewReason = "explicit";
        viewModel.ReviewNote = "opaque";

        await viewModel.ApplyReviewAsync("manual_confirm");

        var mutation = Assert.Single(workflow.Mutations);
        Assert.Equal(("ref-1", "song-2", 0, "needs_review"),
            (mutation.ReferenceId, mutation.SongId, mutation.ExpectedRevision, mutation.ExpectedStatus));
        Assert.Equal("review更新完了", viewModel.StatusTitle);
    }

    [Fact]
    public async Task ManualReviewRowsKeepUnreflectedDraftsAndHideAppliedStatuses()
    {
        var projection = ProjectionWithVisibilityStates();
        var store = new StubManualReviewDraftStore(
        [
            new ManualReviewDraft
            {
                ObservationId = "observation-hold",
                Status = "hold",
                TruthSongId = null,
                Notes = "hold note",
            },
            new ManualReviewDraft
            {
                ObservationId = "observation-confirmed",
                Status = "confirmed",
                TruthSongId = "song-1",
                Notes = "confirmed draft",
            },
            new ManualReviewDraft
            {
                ObservationId = "observation-rejected",
                Status = "rejected",
                TruthSongId = null,
                Notes = "rejected draft",
            },
        ]);
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            new StubProjectionService(projection),
            manualReviewDraftStore: store);

        await viewModel.LoadProjectionAsync();

        Assert.Equal(4, viewModel.ManualReviewRows.Count);
        Assert.Contains(viewModel.ManualReviewRows, row => row.Status == "unreviewed");
        Assert.Contains(viewModel.ManualReviewRows, row => row.Status == "hold");
        Assert.Contains(viewModel.ManualReviewRows, row => row.Status == "confirmed");
        Assert.Contains(viewModel.ManualReviewRows, row => row.Status == "rejected");
        Assert.DoesNotContain(viewModel.ManualReviewRows, row => row.ReferenceId == "hidden-auto");
        Assert.DoesNotContain(viewModel.ManualReviewRows, row => row.ReferenceId == "hidden-manual");
        Assert.DoesNotContain(viewModel.ManualReviewRows, row => row.ReferenceId == "hidden-rejected");

        var holdRow = Assert.Single(
            viewModel.ManualReviewRows,
            row => row.ObservationId == "observation-hold");
        holdRow.Status = "unreviewed";
        Assert.Equal(4, viewModel.ManualReviewRows.Count);
    }

    [Fact]
    public async Task ApplyDraftsUsesOneBatchAndLeavesHoldDraftsUnapplied()
    {
        var projection = ProjectionWithVisibilityStates();
        var store = new StubManualReviewDraftStore(
        [
            new ManualReviewDraft
            {
                ObservationId = "observation-hold",
                Status = "hold",
                TruthSongId = null,
                Notes = "keep",
            },
            new ManualReviewDraft
            {
                ObservationId = "observation-confirmed",
                Status = "confirmed",
                TruthSongId = "song-1",
                Notes = "confirm",
            },
            new ManualReviewDraft
            {
                ObservationId = "observation-rejected",
                Status = "rejected",
                TruthSongId = null,
                Notes = "reject",
            },
        ]);
        var workflow = new StubReviewWorkflowService();
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            new StubProjectionService(projection),
            workflow,
            manualReviewDraftStore: store);

        await viewModel.LoadProjectionAsync();

        Assert.True(await viewModel.ApplyDraftsAsync(), viewModel.StatusMessage);

        Assert.Equal(2, workflow.Mutations.Count);
        Assert.Contains(workflow.Mutations, mutation => mutation.Action == "manual_confirm");
        Assert.Contains(workflow.Mutations, mutation => mutation.Action == "reject");
        Assert.Equal("keep", store.Drafts["observation-hold"].Notes);
        Assert.DoesNotContain("observation-confirmed", store.Drafts.Keys);
        Assert.DoesNotContain("observation-rejected", store.Drafts.Keys);
        Assert.Equal("review一括反映完了", viewModel.StatusTitle);
    }

    [Fact]
    public async Task ReportsCommittedCatalogAndAllowsResyncWhenPostCommitReloadFails()
    {
        var projection = ProjectionWithVisibilityStates();
        var store = new StubManualReviewDraftStore(
        [
            new ManualReviewDraft
            {
                ObservationId = "observation-confirmed",
                Status = "confirmed",
                TruthSongId = "song-1",
                Notes = "confirm",
            },
        ]);
        var workflow = new StubReviewWorkflowService();
        var projectionService = new FailOnceProjectionService(
            projection,
            new InvalidOperationException("projection reload failed"));
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            projectionService,
            workflow,
            manualReviewDraftStore: store);

        await viewModel.LoadProjectionAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => viewModel.ApplyDraftsAsync());

        Assert.Equal("review一括反映済み・後処理未完了", viewModel.StatusTitle);
        Assert.Contains("catalog/historyは反映済み", viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Contains("状態を再取得してください", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("observation-confirmed", store.Drafts.Keys);
        Assert.True(viewModel.CanReloadAfterWrite);
        Assert.False(await viewModel.ApplyDraftsAsync());
        Assert.Single(workflow.Mutations);

        await viewModel.LoadProjectionAsync();
        Assert.Equal("読込完了", viewModel.StatusTitle);
        Assert.False(viewModel.CanReloadAfterWrite);
        Assert.True(viewModel.CanChangeCollectorData);
        Assert.Single(workflow.Mutations);
    }

    [Fact]
    public async Task ReportsPostCommitReceiptFailureWithoutRollbackMessage()
    {
        var projection = ProjectionWithVisibilityStates();
        var store = new StubManualReviewDraftStore(
        [
            new ManualReviewDraft
            {
                ObservationId = "observation-confirmed",
                Status = "confirmed",
                TruthSongId = "song-1",
                Notes = "confirm",
            },
        ]);
        var workflow = new StubReviewWorkflowService(
            new ReviewBatchPostCommitException(
                "Catalog review batch receipt is invalid after the catalog transaction committed.",
                new InvalidOperationException("receipt parse failed")));
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            new StubProjectionService(projection),
            workflow,
            manualReviewDraftStore: store);

        await viewModel.LoadProjectionAsync();

        await Assert.ThrowsAsync<ReviewBatchPostCommitException>(
            () => viewModel.ApplyDraftsAsync());

        Assert.Equal("review一括反映済み・後処理未完了", viewModel.StatusTitle);
        Assert.Contains("catalog/historyは反映済み", viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.DoesNotContain("ロールバック", viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.DoesNotContain("変更していません", viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Contains("observation-confirmed", store.Drafts.Keys);
    }

    [Fact]
    public async Task ReviewedRowsShowCurrentAndPlannedValuesAndBuildCorrections()
    {
        var projection = ProjectionWithVisibilityStates();
        var store = new StubManualReviewDraftStore();
        var workflow = new StubReviewWorkflowService();
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            new StubProjectionService(projection),
            workflow,
            manualReviewDraftStore: store);

        await viewModel.LoadProjectionAsync();

        Assert.Equal(6, viewModel.ReviewedManualReviewRows.Count);
        var confirmed = Assert.Single(
            viewModel.ReviewedManualReviewRows,
            row => row.ReferenceId == "hidden-manual");
        Assert.Equal("manual_confirmed", confirmed.CurrentStatus);
        Assert.Equal("song-1", confirmed.CurrentSongId);
        Assert.Equal("manual_review", confirmed.RegisteredRoute);
        Assert.Equal("2026-07-19T00:00:00+00:00", confirmed.ProcessedAt);

        confirmed.DraftSongId = "song-2";
        confirmed.Notes = "corrected note";
        var rejected = Assert.Single(
            viewModel.ReviewedManualReviewRows,
            row => row.ReferenceId == "hidden-rejected");
        rejected.DraftSongId = "song-1";

        Assert.True(await viewModel.ApplyDraftsAsync(), viewModel.StatusMessage);

        var confirmedMutation = Assert.Single(
            workflow.Mutations,
            mutation => mutation.ReferenceId == "hidden-manual");
        Assert.Equal("reassign", confirmedMutation.Action);
        Assert.Equal("song-1", confirmedMutation.ExpectedSongId);
        Assert.Equal("song-2", confirmedMutation.SongId);
        Assert.Equal("", confirmedMutation.ExpectedNote);
        Assert.Equal("corrected note", confirmedMutation.Note);

        var rejectedMutation = Assert.Single(
            workflow.Mutations,
            mutation => mutation.ReferenceId == "hidden-rejected");
        Assert.Equal("manual_confirm", rejectedMutation.Action);
        Assert.Equal("rejected", rejectedMutation.ExpectedStatus);
        Assert.Null(rejectedMutation.ExpectedSongId);
        Assert.Equal("song-1", rejectedMutation.SongId);
        Assert.DoesNotContain("observation-manual", store.Drafts.Keys);
        Assert.DoesNotContain("observation-applied-rejected", store.Drafts.Keys);
    }

    [Fact]
    public async Task TruthSongSelectionSetsConfirmedAndRejectedClearsSong()
    {
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            new StubProjectionService(Projection()),
            manualReviewDraftStore: new StubManualReviewDraftStore());

        await viewModel.LoadProjectionAsync();
        var row = Assert.Single(viewModel.ManualReviewRows);

        row.TruthSongId = "song-2";
        Assert.Equal("confirmed", row.Status);
        Assert.Contains("Beta", row.TruthSongDisplay, StringComparison.Ordinal);

        row.Status = "rejected";
        Assert.Null(row.TruthSongId);
    }

    [Fact]
    public async Task RowSearchSelectionSurvivesChangingSearchText()
    {
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            new StubProjectionService(Projection()),
            manualReviewDraftStore: new StubManualReviewDraftStore());

        await viewModel.LoadProjectionAsync();
        var row = Assert.Single(viewModel.ManualReviewRows);
        row.SongSearch = "Beta";
        row.SelectedSearchResult = Assert.Single(row.SongChoices);

        row.SongSearch = "Alpha";

        Assert.Equal("song-2", row.TruthSongId);
        Assert.Equal("confirmed", row.Status);
        Assert.Contains("Beta", row.TruthSongDisplay, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConfirmedDraftWithoutTruthSongIsRejectedWithoutWriting()
    {
        var store = new StubManualReviewDraftStore();
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            new StubProjectionService(Projection()),
            manualReviewDraftStore: store);

        await viewModel.LoadProjectionAsync();
        viewModel.SelectedManualReviewRow = Assert.Single(viewModel.ManualReviewRows);
        viewModel.SelectedManualReviewRow.Status = "confirmed";

        Assert.False(await viewModel.SaveDraftsAsync());
        Assert.Equal(0, store.SaveCalls);
        Assert.Contains("truth song", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("入力エラー", viewModel.SelectedManualReviewRow.DraftStateDisplay,
            StringComparison.Ordinal);

        viewModel.SelectedManualReviewRow.Status = "invalid";
        Assert.False(await viewModel.SaveDraftsAsync());
        Assert.Equal(0, store.SaveCalls);
    }

    [Fact]
    public async Task SavesAndReloadsDraftWithoutChangingCatalogReviewState()
    {
        using var database = new TestDatabase(catalog: true);
        var projection = Projection();
        var store = new StubManualReviewDraftStore();
        var workflow = new StubReviewWorkflowService();
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            new StubProjectionService(projection),
            workflow,
            databasePaths: database.Paths,
            manualReviewDraftStore: store);
        await viewModel.LoadProjectionAsync();
        viewModel.SelectedManualReviewRow = Assert.Single(viewModel.ManualReviewRows);
        viewModel.SelectedManualReviewRow.Status = "hold";
        viewModel.SelectedManualReviewRow.Notes = "keep this draft";

        Assert.True(await viewModel.SaveDraftsAsync());
        Assert.Equal("catalog", File.ReadAllText(database.Paths.CatalogPath));
        Assert.Empty(workflow.Mutations);
        Assert.Equal("needs_review", projection.ReviewReferences[0].StoredStatus);
        Assert.Equal(0, projection.ReviewReferences[0].Revision);
        Assert.Empty(projection.ReviewReferences[0].History);
        Assert.Null(projection.ReviewReferences[0].ManualActionId);

        var reloaded = new MainViewModel(
            new StubMasterUpdateService(),
            new StubProjectionService(projection),
            databasePaths: database.Paths,
            manualReviewDraftStore: store);
        await reloaded.LoadProjectionAsync();
        var restored = Assert.Single(reloaded.ManualReviewRows);
        Assert.Equal("hold", restored.Status);
        Assert.Equal("keep this draft", restored.Notes);
        Assert.Equal("保存済み", restored.DraftStateDisplay);
    }

    [Fact]
    public async Task ImportsValidatedDraftsThroughTheExistingStoreAndRefreshesTheScreen()
    {
        using var database = new TestDatabase(catalog: true);
        var projection = Projection();
        var catalogBefore = File.ReadAllBytes(database.Paths.CatalogPath);
        var store = new StubManualReviewDraftStore(
        [
            new ManualReviewDraft
            {
                ObservationId = "observation-1",
                Status = "hold",
                TruthSongId = null,
                Notes = "before import",
            },
        ]);
        var importer = new StubManualReviewXlsxImportService(
            new ManualReviewXlsxImportResult
            {
                Metadata = new Dictionary<string, string>
                {
                    ["schema_version"] = "m5c-manual-review-xlsx-v1",
                },
                Drafts =
                [
                    new ManualReviewDraft
                    {
                        ObservationId = "observation-1",
                        Status = "confirmed",
                        TruthSongId = "song-2",
                        Notes = "from xlsx",
                    },
                ],
            });
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            new StubProjectionService(projection),
            databasePaths: database.Paths,
            manualReviewDraftStore: store,
            manualReviewXlsxImportService: importer);

        await viewModel.LoadProjectionAsync();
        var beforeStatus = projection.ReviewReferences[0].StoredStatus;
        var beforeRevision = projection.ReviewReferences[0].Revision;
        var beforeHistoryCount = projection.ReviewReferences[0].History.Count;

        Assert.True(await viewModel.ImportManualReviewXlsxAsync("edited.xlsx"));

        var row = Assert.Single(viewModel.ManualReviewRows);
        Assert.Equal("confirmed", row.Status);
        Assert.Equal("song-2", row.TruthSongId);
        Assert.Equal("from xlsx", row.Notes);
        Assert.True(row.IsSaved);
        Assert.Equal("from xlsx", store.Drafts["observation-1"].Notes);
        Assert.Equal(1, store.SaveCalls);
        Assert.Equal("XLSX import完了", viewModel.StatusTitle);
        Assert.Equal(beforeStatus, projection.ReviewReferences[0].StoredStatus);
        Assert.Equal(beforeRevision, projection.ReviewReferences[0].Revision);
        Assert.Equal(beforeHistoryCount, projection.ReviewReferences[0].History.Count);
        Assert.Equal(catalogBefore, File.ReadAllBytes(database.Paths.CatalogPath));
        Assert.Equal(1, importer.Calls);
    }

    [Fact]
    public async Task InvalidImportResultDoesNotChangeMemoryOrSavedDrafts()
    {
        var projection = Projection();
        var store = new StubManualReviewDraftStore(
        [
            new ManualReviewDraft
            {
                ObservationId = "observation-1",
                Status = "hold",
                TruthSongId = null,
                Notes = "existing draft",
            },
        ]);
        var importer = new StubManualReviewXlsxImportService(
            new ManualReviewXlsxImportResult
            {
                Metadata = new Dictionary<string, string>(),
                Drafts =
                [
                    new ManualReviewDraft
                    {
                        ObservationId = "observation-1",
                        Status = "confirmed",
                        TruthSongId = "song-1",
                        Notes = "would be changed",
                    },
                    new ManualReviewDraft
                    {
                        ObservationId = "missing-observation",
                        Status = "hold",
                        TruthSongId = null,
                        Notes = "invalid row",
                    },
                ],
            });
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            new StubProjectionService(projection),
            manualReviewDraftStore: store,
            manualReviewXlsxImportService: importer);

        await viewModel.LoadProjectionAsync();
        var rowBefore = Assert.Single(viewModel.ManualReviewRows);
        Assert.Equal("existing draft", rowBefore.Notes);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => viewModel.ImportManualReviewXlsxAsync("invalid.xlsx"));

        var rowAfter = Assert.Single(viewModel.ManualReviewRows);
        Assert.Equal("existing draft", rowAfter.Notes);
        Assert.Equal("hold", rowAfter.Status);
        Assert.Equal("existing draft", store.Drafts["observation-1"].Notes);
        Assert.Equal(0, store.SaveCalls);
        Assert.Equal("XLSX import失敗", viewModel.StatusTitle);
        Assert.Contains("missing-observation", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MasterSearchUsesCanonicalAliasPrefixPartialArtistAndIdOrder()
    {
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            new StubProjectionService(Projection()),
            manualReviewDraftStore: new StubManualReviewDraftStore());
        await viewModel.LoadProjectionAsync();

        viewModel.SongSearch = "Alpha";
        Assert.Equal("song-1", viewModel.SongChoices.First().SongId);
        viewModel.SongSearch = "Alpha Alias";
        Assert.Equal("song-1", viewModel.SongChoices.First().SongId);
        viewModel.SongSearch = "Al";
        Assert.Equal("song-1", viewModel.SongChoices.First().SongId);
        viewModel.SongSearch = "pha";
        Assert.Equal("song-1", viewModel.SongChoices.First().SongId);
        viewModel.SongSearch = "Artist B";
        Assert.Equal("song-2", viewModel.SongChoices.First().SongId);
        viewModel.SongSearch = "song-2";
        Assert.Equal("song-2", viewModel.SongChoices.First().SongId);
    }

    [Fact]
    public async Task StatusCountsChangeImmediatelyAndSavePersistsEveryDirtyRow()
    {
        var projection = ProjectionWithVisibilityStates();
        var store = new StubManualReviewDraftStore();
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            new StubProjectionService(projection),
            manualReviewDraftStore: store);
        await viewModel.LoadProjectionAsync();

        Assert.Equal(4, viewModel.ManualReviewUnreviewedCount);
        Assert.Equal(0, viewModel.ManualReviewConfirmedCount);
        Assert.Equal(0, viewModel.ManualReviewRejectedCount);
        Assert.Equal(0, viewModel.ManualReviewHoldCount);
        foreach (var row in viewModel.ManualReviewRows)
        {
            row.Status = "hold";
            row.Notes = $"note for {row.ObservationId}";
        }

        Assert.Equal(0, viewModel.ManualReviewUnreviewedCount);
        Assert.Equal(4, viewModel.ManualReviewHoldCount);
        Assert.True(await viewModel.SaveDraftsAsync());

        Assert.Equal(4, store.Drafts.Count);
        Assert.All(viewModel.ManualReviewRows, row => Assert.True(row.IsSaved));
        Assert.Equal(0, viewModel.ManualReviewUnreviewedCount);
        Assert.Equal(4, viewModel.ManualReviewHoldCount);
    }

    [Fact]
    public async Task BulkApplyDraftSaveKeepsConfirmedAndRejectedRowsInUnreviewedList()
    {
        var projection = ProjectionWithVisibilityStates();
        var store = new StubManualReviewDraftStore();
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            new StubProjectionService(projection),
            manualReviewDraftStore: store);
        await viewModel.LoadProjectionAsync();

        var confirmed = Assert.Single(
            viewModel.ManualReviewRows,
            row => row.ObservationId == "observation-confirmed");
        var rejected = Assert.Single(
            viewModel.ManualReviewRows,
            row => row.ObservationId == "observation-rejected");
        confirmed.TruthSongId = "song-1";
        rejected.Status = "rejected";

        Assert.True(await viewModel.SaveDraftsAsync());

        Assert.Equal(4, viewModel.ManualReviewRows.Count);
        Assert.Equal("confirmed", confirmed.Status);
        Assert.Equal("rejected", rejected.Status);
        Assert.True(confirmed.IsSaved);
        Assert.True(rejected.IsSaved);
        Assert.Equal("needs_review", projection.ReviewReferences
            .Single(reference => reference.CandidateEvaluation.ObservationId == "observation-confirmed")
            .StoredStatus);
        Assert.Equal("unresolved", projection.ReviewReferences
            .Single(reference => reference.CandidateEvaluation.ObservationId == "observation-rejected")
            .StoredStatus);
    }

    [Fact]
    public async Task OneInvalidDirtyRowBlocksTheWholeDraftSaveAndShowsItsError()
    {
        var projection = ProjectionWithVisibilityStates();
        var store = new StubManualReviewDraftStore();
        var viewModel = new MainViewModel(
            new StubMasterUpdateService(),
            new StubProjectionService(projection),
            manualReviewDraftStore: store);
        await viewModel.LoadProjectionAsync();
        var invalid = viewModel.ManualReviewRows[0];
        invalid.Status = "confirmed";
        viewModel.ManualReviewRows[1].Notes = "also dirty";

        Assert.False(await viewModel.SaveDraftsAsync());

        Assert.Equal(0, store.SaveCalls);
        Assert.Contains("入力エラー", invalid.DraftStateDisplay, StringComparison.Ordinal);
        Assert.Contains("truth song", invalid.ValidationError, StringComparison.Ordinal);
        Assert.False(viewModel.ManualReviewRows[1].IsSaved);
    }

    private static ReviewProjection ProjectionWithVisibilityStates()
    {
        var projection = Projection();
        projection.ReviewReferences.Clear();
        projection.ReviewReferences.Add(ReferenceWithStatus(
            "visible-unreviewed", "needs_review", "observation-unreviewed"));
        projection.ReviewReferences.Add(ReferenceWithStatus(
            "visible-hold", "unresolved", "observation-hold"));
        projection.ReviewReferences.Add(ReferenceWithStatus(
            "visible-confirmed", "needs_review", "observation-confirmed"));
        projection.ReviewReferences.Add(ReferenceWithStatus(
            "visible-rejected", "unresolved", "observation-rejected"));
        projection.ReviewReferences.Add(ReferenceWithStatus(
            "hidden-auto", "auto_confirmed", "observation-auto"));
        projection.ReviewReferences.Add(ReferenceWithStatus(
            "hidden-manual", "manual_confirmed", "observation-manual"));
        projection.ReviewReferences.Add(ReferenceWithStatus(
            "hidden-rejected", "rejected", "observation-applied-rejected"));
        projection.ReviewReferences.Add(ReferenceWithStatuses(
            "hidden-auto-drift", "needs_review", "auto_confirmed", "observation-auto-drift"));
        projection.ReviewReferences.Add(ReferenceWithStatuses(
            "hidden-manual-drift", "needs_review", "manual_confirmed", "observation-manual-drift"));
        projection.ReviewReferences.Add(ReferenceWithStatuses(
            "hidden-rejected-drift", "orphaned", "rejected", "observation-rejected-drift"));
        return projection;
    }

    private static ReviewReference ReferenceWithStatus(
        string referenceId,
        string status,
        string observationId) => ReferenceWithStatuses(referenceId, status, status, observationId);

    private static ReviewReference ReferenceWithStatuses(
        string referenceId,
        string reviewStatus,
        string storedStatus,
        string observationId) => new()
        {
            SourceImagePath = @"C:\data\source.png",
            ReferenceId = referenceId,
            ReviewStatus = reviewStatus,
            CurrentStatus = storedStatus,
            CurrentSongId = storedStatus is "auto_confirmed" or "manual_confirmed"
                ? "song-1"
                : null,
            Reason = "needs review",
            ObservedTitle = "Observed title",
            ObservedArtist = "Observed artist",
            ObservationStatus = "ok",
            MasterDrift = false,
            FeatureExtractorVersion = "m5-jacket-v2",
            AssignedSong = null,
            Candidates = [],
            StoredStatus = storedStatus,
            Revision = 0,
            ManualActionId = null,
            ManualNote = "",
            Notes = "",
            RegisteredRoute = storedStatus is "auto_confirmed" ? "jacket_gate" : "manual_review",
            ProcessedAt = "2026-07-19T00:00:00+00:00",
            History = [],
            CandidateEvaluation = new CandidateEvaluation
            {
                EvaluationSchemaVersion = "m5c-unresolved-candidate-evaluation-v1",
                MethodVersion = "tesseract-autocontrast-v1",
                ObservationId = observationId,
                Classification = storedStatus is "auto_confirmed" or "manual_confirmed" or "rejected"
                ? "not_eligible"
                : "ambiguous",
                Reason = "needs_review",
                JacketPreviewPath = null,
                Title = new CandidateEvaluationField
                {
                    Raw = "Observed title",
                    Normalized = "observed title",
                    Confidence = 0.9,
                    Status = "ok",
                    FailureReason = "",
                },
                Artist = new CandidateEvaluationField
                {
                    Raw = "Observed artist",
                    Normalized = "observed artist",
                    Confidence = 0.9,
                    Status = "ok",
                    FailureReason = "",
                },
                Candidates = [],
            },
        };

    private static ReviewProjection Projection() => new()
    {
        ProjectionSchemaVersion = 7,
        ResultTextFeatures = new()
        {
            Songs = [new("song-1", 1, 1, "complete"), new("song-2", 1, 0, "missing artist")],
        },
        NearJackets = new("available", null, 0.12m, 0, 0, 0, []),
        ReleaseReadiness = new(new(1, "blocked"), new(1, "blocked"), new(0, "passed"),
            new("not_run"), "blocked"),
        Master = new ProjectionMaster
        {
            Path = "master.sqlite",
            MasterVersion = "master-v1",
            SourceHash = "hash",
            SongCount = 2,
            ChartCount = 2,
            GrandPrixSongCount = 2,
        },
        Catalog = new ProjectionCatalog
        {
            Path = "catalog.sqlite",
            CatalogIdentity = "ddrgp-local-jacket-reference-catalog",
            SchemaVersion = 1,
            CreatedAt = "now",
            CurrentFeatureExtractorVersion = "m5-jacket-v2",
        },
        Coverage = new ProjectionCoverage
        {
            GrandPrixSongCount = 2,
            StatusCounts = new Dictionary<string, int> { ["needs_review"] = 1, ["uncollected"] = 1 },
            OrphanedReferenceCount = 0,
            OrphanReasonCounts = [],
            UnassignedUnresolvedObservationCount = 0,
        },
        Songs =
        [
            new ProjectionSong
            {
                SongId = "song-1", Title = "Alpha", Artist = "A", MasterVersion = "master-v1",
                CoverageStatus = "needs_review", ReferenceCount = "1", Reason = "opaque reason",
                Aliases = ["Alpha Alias"],
            },
            new ProjectionSong
            {
                SongId = "song-2", Title = "Beta", Artist = "Artist B", MasterVersion = "master-v1",
                CoverageStatus = "uncollected", ReferenceCount = "0", Reason = "",
                Aliases = [],
            },
        ],
        ReviewReferences =
        [
            new ReviewReference
            {
                SourceImagePath = @"C:\data\source.png",
                ReferenceId = "ref-1", ReviewStatus = "needs_review", Reason = "opaque reason",
                CurrentStatus = "needs_review", CurrentSongId = null,
                ObservedTitle = "Alpha", ObservedArtist = "?", ObservationStatus = "ok",
                MasterDrift = false, FeatureExtractorVersion = "m5-jacket-v2", Candidates = [],
                StoredStatus = "needs_review",
                Revision = 0,
                ManualActionId = null,
                ManualNote = "",
                Notes = "",
                RegisteredRoute = "",
                ProcessedAt = "2026-07-19T00:00:00+00:00",
                History = [],
                CandidateEvaluation = new CandidateEvaluation
                {
                    EvaluationSchemaVersion = "m5c-unresolved-candidate-evaluation-v1",
                    MethodVersion = "tesseract-autocontrast-v1",
                    ObservationId = "observation-1",
                    Classification = "ambiguous",
                    Reason = "title_match_artist_mismatch",
                    JacketPreviewPath = null,
                    Title = new CandidateEvaluationField
                    {
                        Raw = "Alpha", Normalized = "alpha", Confidence = 0.95,
                        Status = "ok", FailureReason = "",
                    },
                    Artist = new CandidateEvaluationField
                    {
                        Raw = "?", Normalized = "?", Confidence = 0.95,
                        Status = "ok", FailureReason = "",
                    },
                    Candidates =
                    [
                        new CandidateEvaluationSong
                        {
                            SongId = "song-1", Title = "Alpha", Artist = "A",
                        },
                    ],
                },
            },
        ],
    };

    private sealed class StubManualReviewDraftStore(
        IEnumerable<ManualReviewDraft>? initialDrafts = null) : IManualReviewDraftStore
    {
        public Dictionary<string, ManualReviewDraft> Drafts { get; } = (initialDrafts ?? [])
            .ToDictionary(draft => draft.ObservationId, StringComparer.Ordinal);

        public int SaveCalls { get; private set; }

        public Task<IReadOnlyDictionary<string, ManualReviewDraft>> LoadAsync(
            CancellationToken cancellationToken)
        {
            IReadOnlyDictionary<string, ManualReviewDraft> snapshot =
                Drafts.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
            return Task.FromResult(snapshot);
        }

        public Task SaveAsync(
            IReadOnlyCollection<ManualReviewDraft> drafts,
            CancellationToken cancellationToken)
        {
            SaveCalls++;
            Drafts.Clear();
            foreach (var draft in drafts)
            {
                Drafts[draft.ObservationId] = draft;
            }
            return Task.CompletedTask;
        }
    }

    private sealed class StubManualReviewXlsxImportService(
        ManualReviewXlsxImportResult result) : IManualReviewXlsxImportService
    {
        public int Calls { get; private set; }

        public Task<ManualReviewXlsxImportResult> ImportManualReviewXlsxAsync(
            string masterPath,
            string catalogPath,
            string inputPath,
            CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(result);
        }
    }

    private sealed class StubReferenceDeletionService : IReferenceDeletionService
    {
        public (string ReferenceId, int Revision, string Status, string? SongId) Request { get; private set; }

        public Task<ReferenceDeletionReceipt> DeleteAsync(
            string catalogPath,
            string referenceId,
            int expectedRevision,
            string expectedStatus,
            string? expectedSongId,
            CancellationToken cancellationToken)
        {
            Request = (referenceId, expectedRevision, expectedStatus, expectedSongId);
            return Task.FromResult(new ReferenceDeletionReceipt(
                referenceId,
                true,
                expectedSongId ?? "song-1",
                expectedStatus,
                expectedRevision));
        }
    }

    private sealed class StubProjectionService(ReviewProjection projection) : IProjectionService
    {
        public Task<ReviewProjection> LoadAsync(
            string masterPath,
            string catalogPath,
            CancellationToken cancellationToken) => Task.FromResult(projection);
    }

    private sealed class StubOfficialJacketSnapshotService(
        OfficialJacketSnapshotMetadata? loadedMetadata,
        OfficialJacketSnapshotMetadata? updatedMetadata = null,
        Exception? updateException = null) : IOfficialJacketSnapshotService
    {
        public OfficialJacketSnapshotMetadata? LoadedMetadata { get; private set; }
        public List<OfficialJacketSnapshotProgress> Progresses { get; } = [];
        public bool FullRefresh { get; private set; }

        public Task<OfficialJacketSnapshotMetadata?> LoadAsync(
            CancellationToken cancellationToken)
        {
            LoadedMetadata = loadedMetadata;
            return Task.FromResult(loadedMetadata);
        }

        public Task<OfficialJacketSnapshotUpdateResult> UpdateAsync(
            IProgress<OfficialJacketSnapshotProgress>? progress,
            CancellationToken cancellationToken,
            bool fullRefresh = false)
        {
            FullRefresh = fullRefresh;
            if (updateException is not null)
            {
                return Task.FromException<OfficialJacketSnapshotUpdateResult>(updateException);
            }

            var unknownPageProgress = new OfficialJacketSnapshotProgress("pages", 0, null);
            var pageProgress = new OfficialJacketSnapshotProgress("pages", 27, 27);
            var jacketProgress = new OfficialJacketSnapshotProgress("jackets", 1241, 1287);
            Progresses.Add(unknownPageProgress);
            Progresses.Add(pageProgress);
            Progresses.Add(jacketProgress);
            progress?.Report(unknownPageProgress);
            progress?.Report(pageProgress);
            progress?.Report(jacketProgress);
            return Task.FromResult(new OfficialJacketSnapshotUpdateResult(
                updatedMetadata ?? loadedMetadata
                    ?? throw new InvalidOperationException("updated metadata is missing")));
        }
    }

    private sealed class SequenceProjectionService(
        ReviewProjection first,
        Exception second) : IProjectionService
    {
        private int callCount;

        public Task<ReviewProjection> LoadAsync(
            string masterPath,
            string catalogPath,
            CancellationToken cancellationToken)
        {
            callCount++;
            return callCount == 1
                ? Task.FromResult(first)
                : Task.FromException<ReviewProjection>(second);
        }
    }

    private sealed class FailOnceProjectionService(
        ReviewProjection projection,
        Exception failure) : IProjectionService
    {
        private int callCount;

        public Task<ReviewProjection> LoadAsync(
            string masterPath,
            string catalogPath,
            CancellationToken cancellationToken)
        {
            callCount++;
            return callCount == 2
                ? Task.FromException<ReviewProjection>(failure)
                : Task.FromResult(projection);
        }
    }

    private sealed class RecordingProjectionService(ReviewProjection projection) : IProjectionService
    {
        public List<(string Master, string Catalog)> Loads { get; } = [];

        public Task<ReviewProjection> LoadAsync(
            string masterPath,
            string catalogPath,
            CancellationToken cancellationToken)
        {
            Loads.Add((masterPath, catalogPath));
            return Task.FromResult(projection);
        }
    }

    private sealed class FailingProjectionService(Exception exception) : IProjectionService
    {
        public Task<ReviewProjection> LoadAsync(
            string masterPath,
            string catalogPath,
            CancellationToken cancellationToken) =>
            Task.FromException<ReviewProjection>(exception);
    }

    private sealed class EmptyWindowEnumerator : IWindowEnumerator
    {
        public Task<IReadOnlyList<WindowCandidate>> EnumerateAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<WindowCandidate>>([]);

        public WindowIdentitySnapshot? TryGetSnapshot(nint handle) => null;
    }

    private sealed class UnsupportedCaptureFactory : IWindowCaptureSessionFactory
    {
        public bool IsSupported => false;

        public Task<IWindowCaptureFrameSource> StartAsync(
            WindowIdentitySnapshot target,
            CancellationToken cancellationToken = default) =>
            Task.FromException<IWindowCaptureFrameSource>(
                new InvalidOperationException("capture is unsupported in test"));
    }

    private sealed class NoopCheckpointStore : IObservationCheckpointStore
    {
        public Task SaveAsync(
            ObservationCheckpoint checkpoint,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<ObservationCheckpoint> LoadAsync(
            string sessionId,
            CancellationToken cancellationToken = default) =>
            Task.FromException<ObservationCheckpoint>(
                new InvalidOperationException("checkpoint is not expected in test"));
    }

    private sealed class NoopArtifactPublisher : IObservationArtifactPublisher
    {
        public Task<ArtifactPublishReceipt> PublishAsync(
            ObservationArtifact artifact,
            ObservationCheckpoint checkpoint,
            CancellationToken cancellationToken = default) =>
            Task.FromException<ArtifactPublishReceipt>(
                new InvalidOperationException("artifact publish is not expected in test"));

        public Task RollbackAsync(
            ArtifactPublishReceipt receipt,
            ObservationCheckpoint? previousCheckpoint,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class NoopCatalogAdapter : IObservationCatalogAdapter
    {
        public Task<IReadOnlySet<CompositeObservationIdentity>> LoadCompositeIdentitySetAsync(
            ObservationSessionIdentity session,
            string catalogPath,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlySet<CompositeObservationIdentity>>(
                new HashSet<CompositeObservationIdentity>());

        public Task ValidateSessionAsync(
            ObservationSessionIdentity session,
            string catalogPath,
            string masterPath,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task ValidateReceiptAsync(
            ObservationCheckpointObservation observation,
            ObservationArtifact artifact,
            string catalogPath,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<CatalogIngestReceipt> IngestAsync(
            ObservationArtifact artifact,
            string sourceImagePath,
            string catalogPath,
            string masterPath,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new CatalogIngestReceipt(
                CatalogIngestDisposition.Existing,
                "reference-test",
                "existing"));
    }

    private sealed class TestDatabase : IDisposable
    {
        public TestDatabase(bool master = false, bool catalog = false)
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                $"ddrgp-main-view-model-tests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
            Paths = CollectorDatabasePaths.FromRepositoryRoot(Root);
            if (master || catalog)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Paths.MasterPath)!);
            }
            if (master)
            {
                File.WriteAllText(Paths.MasterPath, "master");
            }
            if (catalog)
            {
                File.WriteAllText(Paths.CatalogPath, "catalog");
            }
        }

        public string Root { get; }
        public CollectorDatabasePaths Paths { get; }

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }

    private sealed class StubCatalogInitializationService(string catalogPath)
        : ICatalogInitializationService
    {
        public int Calls { get; private set; }

        public Task EnsureCreatedAsync(CancellationToken cancellationToken)
        {
            Calls++;
            Directory.CreateDirectory(Path.GetDirectoryName(catalogPath)!);
            File.WriteAllText(catalogPath, "created-catalog");
            return Task.CompletedTask;
        }
    }

    private sealed class StubMasterUpdateService(
        Exception? updateException = null,
        Exception? inspectException = null,
        string generatedAt = "") : IMasterUpdateService
    {
        public List<string> InspectedPaths { get; } = [];
        public List<string> UpdateTargets { get; } = [];

        public Task<MasterSummary> InspectAsync(
            string path,
            CancellationToken cancellationToken)
        {
            InspectedPaths.Add(path);
            return inspectException is null
                ? Task.FromResult(new MasterSummary("master-v1", "hash", 1, 1, 1, generatedAt))
                : Task.FromException<MasterSummary>(inspectException);
        }

        public Task<MasterUpdateResult> UpdateAsync(
            string targetPath,
            CancellationToken cancellationToken)
        {
            UpdateTargets.Add(targetPath);
            if (updateException is not null)
            {
                return Task.FromException<MasterUpdateResult>(updateException);
            }
            return Task.FromResult(new MasterUpdateResult(
                new MasterSummary("master-v1", "old", 1, 1, 1, generatedAt),
                new MasterSummary("master-v2", "new", 2, 2, 2, generatedAt)));
        }
    }

    private sealed class StubReviewWorkflowService(
        Exception? batchException = null) : IReviewWorkflowService
    {
        public List<ReviewMutation> Mutations { get; } = [];
        public int BatchCalls { get; private set; }

        public Task<ReviewMutationReceipt> ApplyAsync(
            string masterPath,
            string catalogPath,
            ReviewMutation mutation,
            CancellationToken cancellationToken)
        {
            Mutations.Add(mutation);
            return Task.FromResult(new ReviewMutationReceipt(
                mutation.ActionId,
                mutation.ReferenceId,
                mutation.Action,
                "manual_confirmed",
                mutation.SongId,
                mutation.ExpectedRevision + 1,
                false));
        }

        public Task<ReviewMutationBatchReceipt> ApplyBatchAsync(
            string masterPath,
            string catalogPath,
            IReadOnlyCollection<ReviewMutation> mutations,
            CancellationToken cancellationToken)
        {
            BatchCalls++;
            Mutations.AddRange(mutations);
            if (batchException is not null)
            {
                return Task.FromException<ReviewMutationBatchReceipt>(batchException);
            }
            return Task.FromResult(new ReviewMutationBatchReceipt(
                mutations.Count,
                mutations.Count,
                0,
                mutations.Select(mutation => new ReviewMutationReceipt(
                    mutation.ActionId,
                    mutation.ReferenceId,
                    mutation.Action,
                    mutation.Action == "reject" ? "rejected" : "manual_confirmed",
                    mutation.SongId,
                    mutation.ExpectedRevision + 1,
                    false)).ToList()));
        }
    }
}
