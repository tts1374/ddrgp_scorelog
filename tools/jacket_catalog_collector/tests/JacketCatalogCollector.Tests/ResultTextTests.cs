using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace JacketCatalogCollector.Tests;

public sealed class ResultTextTests
{
    [Fact]
    public void ProjectionValidatesPairAndReadinessAgainstExistingRows()
    {
        var loader = new ProjectionJsonLoader();
        var projection = loader.Load(ProjectionJson().ToJsonString());
        Assert.Equal("B", Assert.Single(projection.NearJackets.Pairs).RiskBand);
        Assert.Equal(1, projection.ReleaseReadiness.NearM7Missing.Count);
        foreach (var mutate in new Action<JsonObject>[]
        {
            json => json.Remove("result_text_features"),
            json => json["result_text_features"]!["songs"]![0]!["title_count"] = "1",
            json => json["result_text_features"]!["songs"]![0]!["status"] = "unknown",
            json => json["result_text_features"]!["songs"]![1]!["song_id"] = "song-1",
            json => json["near_jacket_inventory"]!["song_count"] = 1,
            json => json["near_jacket_inventory"]!["pairs"]![0]!["distance"] = 0.049999,
            json => json["near_jacket_inventory"]!["pairs"]![0]!["reference_id_b"] = "reference-1",
            json => json["near_jacket_inventory"]!["pairs"]![0]!["feature_status_b"] = "complete",
            json => json["near_jacket_inventory"]!["pairs"]![0]!["collection_required"] = false,
            json => json["near_jacket_inventory"]!["pairs"]![0]!["rank"] = 2,
            json => json["release_readiness"]!["bind_release_pair"]!["status"] = "passed",
            json => json["release_readiness"]!["near_m7_missing"]!["count"] = 2,
        })
        {
            var json = ProjectionJson();
            mutate(json);
            Assert.Throws<InvalidOperationException>(() => loader.Load(json.ToJsonString()));
        }

        var unavailable = ProjectionJson();
        unavailable["near_jacket_inventory"] = JsonNode.Parse("""
            {"status":"unavailable","reason":"invalid_confirmed_feature","threshold":0.12,
             "pair_count":null,"song_count":null,"incomplete_song_count":null,"pairs":[]}
            """);
        unavailable["release_readiness"]!["near_m7_missing"] =
            JsonNode.Parse("""{"count":null,"status":"unavailable"}""");
        Assert.Null(loader.Load(unavailable.ToJsonString()).NearJackets.SongCount);
        unavailable["near_jacket_inventory"]!["pair_count"] = 0;
        Assert.Throws<InvalidOperationException>(() => loader.Load(unavailable.ToJsonString()));
    }

    [Fact]
    public async Task SelectsEitherSideAndFiltersLibraryWhileDiscardingChangedInput()
    {
        var (model, _, _) = await CreateModelAsync();
        var pair = Assert.Single(model.VisibleNearPairs);
        Assert.Null(pair.Left.SourceImagePath);
        Assert.Null(model.SelectedResultSong);
        model.SelectResultSong(pair.Right);
        Assert.True(pair.Right.IsSelected);
        Assert.False(pair.Left.IsSelected);
        Assert.Equal("missing artist", model.SelectedResultSong!.Status);
        await model.AcquireResultAsync(_ => Task.FromResult(new byte[] { 1 }), true, CancellationToken.None);
        Assert.True(model.CanRegisterResult);

        model.SelectResultSong(pair.Left);
        Assert.True(pair.Left.IsSelected);
        Assert.Null(model.ResultPreview);
        model.SetResultMode(png: true);
        await model.AcquireResultAsync(_ => Task.FromResult(new byte[] { 2 }), false, CancellationToken.None);
        Assert.True(model.CanRegisterResult);
        model.SetResultMode(png: false);
        Assert.Null(model.ResultPreview);
        await model.AcquireResultAsync(_ => throw new IOException("bad input"), true, CancellationToken.None);
        Assert.True(model.ResultNoticeIsError);
        Assert.False(model.CanRegisterResult);

        model.LibraryResultTextFilter = "missing";
        Assert.Equal("Beta", Assert.Single(model.Songs).Title);
        model.LibraryResultTextFilter = "complete";
        Assert.Equal("Alpha", Assert.Single(model.Songs).Title);
    }

    [Fact]
    public async Task AcquireLocksOtherOperationsAndCancellationClearsPreview()
    {
        var (model, _, _) = await CreateModelAsync();
        var pair = Assert.Single(model.VisibleNearPairs);
        model.SelectResultSong(pair.Right);
        using var cancellation = new CancellationTokenSource();
        var input = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var acquire = model.AcquireResultAsync(token => input.Task.WaitAsync(token), true, cancellation.Token);

        Assert.True(model.CanStopResult);
        Assert.False(model.CanUpdateMaster);
        Assert.False(model.CanStartCollection);
        Assert.False(model.CanUseManualReviewActions);
        Assert.False(model.CanRegisterResult);
        model.SetResultMode(png: true);
        model.SelectResultSong(pair.Left);
        Assert.True(model.IsResultLiveMode);
        Assert.Same(pair.Right, model.SelectedResultSong);

        cancellation.Cancel();
        await acquire;
        Assert.False(model.CanStopResult);
        Assert.False(model.HasResultPreview);
        Assert.True(model.CanAcquireResult);
    }

    [Theory]
    [InlineData("complete")]
    [InlineData("incomplete")]
    [InlineData("unavailable")]
    public async Task RegisterUsesPreviewBytesAndRefreshesOrMarksLastProjectionStale(string reload)
    {
        var (model, projections, service) = await CreateModelAsync();
        model.SelectResultSong(Assert.Single(model.VisibleNearPairs).Right);
        model.SetResultMode(png: true);
        model.NearPairFilter = "missing";
        byte[] png = [9, 8, 7];
        await model.AcquireResultAsync(_ => Task.FromResult(png), false, CancellationToken.None);
        projections.Next = reload == "unavailable" ? null : new ProjectionJsonLoader().Load(
            ProjectionJson(complete: reload == "complete").ToJsonString());
        var pending = new TaskCompletionSource<ResultTextReceipt>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Pending = pending.Task;
        var register = model.RegisterResultAsync();
        Assert.False(model.CanAdjustResult);
        Assert.False(model.CanStopResult);
        Assert.False(model.CanUpdateOfficialSnapshot);
        Assert.Same(png, service.WrittenPng);
        Assert.Equal("song-2", service.WrittenSong);
        Assert.Equal("master-v1", service.WrittenMaster!.MasterVersion);
        Assert.Equal("abc123", service.WrittenMaster.SourceHash);
        Assert.False(service.WrittenLive);
        pending.SetResult(new ResultTextReceipt(1, 1));
        await register;

        var failReload = reload != "complete";
        Assert.False(model.HasResultPreview);
        Assert.Equal(failReload, model.CanReloadAfterWrite);
        Assert.Equal(failReload ? "1 曲" : "0 曲", model.NearRailDisplay);
        Assert.Contains("新規 1 件 · 重複 1 件", model.ResultNotice);
        if (failReload)
            Assert.Single(model.VisibleNearPairs);
        else
            Assert.Empty(model.VisibleNearPairs);
    }

    [Fact]
    public async Task M7RegistrationInvalidatesPassedReleaseEvenWhenCoverageCountsStayTheSame()
    {
        var paths = CollectorDatabasePaths.FromRepositoryRoot(Path.Combine(
            CollectorDatabasePaths.Resolve().RepositoryRoot, "tmp", $"issue-323-m7-{Guid.NewGuid():N}"));
        var json = ProjectionJson(complete: true);
        json["master"]!["path"] = paths.MasterPath;
        json["catalog"]!["path"] = paths.CatalogPath;
        var projection = new ProjectionSource { Next = new ProjectionJsonLoader().Load(json.ToJsonString()) };
        var result = new ResultService { Pending = Task.FromResult(new ResultTextReceipt(0, 2)) };
        var runner = new StubProcessRunner((request, _) =>
            Task.FromResult(ReleaseVerificationTests.Receipt(request, paths)));
        var model = new MainViewModel(new MasterService(), projection,
            databasePaths: paths, resultTextService: result,
            releaseVerificationService: new ReleaseVerificationService(runner, paths));
        await model.LoadProjectionAsync();
        await model.VerifyReleaseAsync();
        Assert.Equal(ReleaseVerificationState.Passed, model.ReleaseState);
        model.SelectResultSong(Assert.Single(model.VisibleNearPairs).Right);
        model.SetResultMode(png: true);
        await model.AcquireResultAsync(_ => Task.FromResult<byte[]>([9, 8, 7]), false, CancellationToken.None);

        await model.RegisterResultAsync();

        Assert.Equal("song-2", result.WrittenSong);
        Assert.Equal(ReleaseVerificationState.NotRun, model.ReleaseState);
    }

    private static async Task<(MainViewModel, ProjectionSource, ResultService)> CreateModelAsync()
    {
        var projections = new ProjectionSource
        {
            Next = new ProjectionJsonLoader().Load(ProjectionJson().ToJsonString()),
        };
        var resultService = new ResultService();
        var model = new MainViewModel(new MasterService(), projections,
            databasePaths: CollectorDatabasePaths.FromRepositoryRoot(Path.GetTempPath()),
            resultTextService: resultService);
        await model.LoadProjectionAsync(CancellationToken.None);
        return (model, projections, resultService);
    }

    private static JsonObject ProjectionJson(bool complete = false)
    {
        var json = JsonNode.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "fixtures", "current.json")))!.AsObject();
        var songs = json["songs"]!.AsArray();
        var song = songs[0]!.DeepClone();
        song["song_id"] = "song-2";
        song["title"] = "Beta";
        songs.Add(song);
        json["master"]!["song_count"] = 2;
        json["master"]!["grand_prix_song_count"] = 2;
        json["coverage"]!["grand_prix_song_count"] = 2;
        json["coverage"]!["status_counts"]!["referenced"] = 2;

        var reviews = json["review_references"]!.AsArray();
        var second = reviews[0]!.DeepClone();
        second["reference_id"] = "reference-2";
        second["current_song_id"] = "song-2";
        second["assigned_song"]!["song_id"] = "song-2";
        second["history"]![0]!["after_song_id"] = "song-2";
        reviews.Add(second);
        var statuses = json["result_text_features"]!["songs"]!.AsArray();
        statuses[0]!["title_count"] = 1;
        statuses[0]!["artist_count"] = 1;
        statuses[0]!["status"] = "complete";
        var status = complete ? "complete" : "missing artist";
        statuses.Add(new JsonObject
        {
            ["song_id"] = "song-2", ["title_count"] = 1,
            ["artist_count"] = complete ? 1 : 0, ["status"] = status,
        });
        json["near_jacket_inventory"] = JsonNode.Parse($$"""
            {"status":"available","reason":null,"threshold":0.12,"pair_count":1,"song_count":2,
             "incomplete_song_count":{{(complete ? 0 : 1)}},"pairs":[{"rank":1,"song_id_a":"song-1",
             "song_id_b":"song-2","reference_id_a":"reference-1","reference_id_b":"reference-2",
             "distance":0.05,"risk_band":"B","common_chart_signatures":[
             {"play_style":"SINGLE","difficulty":"EXPERT","level":15}],
             "feature_status_a":"complete","feature_status_b":"{{status}}",
             "collection_required":{{(complete ? "false" : "true")}}}]}
            """);
        json["release_readiness"]!["near_m7_missing"]!["count"] = complete ? 0 : 1;
        json["release_readiness"]!["near_m7_missing"]!["status"] = complete ? "passed" : "blocked";
        json["release_readiness"]!["status"] = complete ? "ready_to_validate" : "blocked";
        return json;
    }

    private sealed class ProjectionSource : IProjectionService
    {
        public ReviewProjection? Next { get; set; }
        public Task<ReviewProjection> LoadAsync(string masterPath, string catalogPath, CancellationToken token)
            => Task.FromResult(Next ?? throw new InvalidOperationException("reload failed"));
    }

    private sealed class ResultService : IResultTextService
    {
        public byte[]? WrittenPng { get; private set; }
        public string? WrittenSong { get; private set; }
        public ProjectionMaster? WrittenMaster { get; private set; }
        public bool WrittenLive { get; private set; }
        public Task<ResultTextReceipt>? Pending { get; set; }

        public Task<ResultTextPreview> PreviewAsync(byte[] png, CancellationToken token)
        {
            var frame = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Gray8, null, new byte[] { 0 }, 1);
            frame.Freeze();
            return Task.FromResult(new ResultTextPreview(frame, frame, frame));
        }

        public Task<ResultTextReceipt> RegisterAsync(
            byte[] png, string songId, ProjectionMaster master, bool live, CancellationToken token)
        {
            WrittenPng = png;
            WrittenSong = songId;
            WrittenMaster = master;
            WrittenLive = live;
            return Pending!;
        }
    }

    private sealed class MasterService : IMasterUpdateService
    {
        public Task<MasterSummary> InspectAsync(string path, CancellationToken token) =>
            Task.FromResult(new MasterSummary("master-v1", "abc123", 2, 2, 2));

        public Task<MasterUpdateResult> UpdateAsync(
            string masterPath, CancellationToken token) => throw new NotSupportedException();
    }
}
