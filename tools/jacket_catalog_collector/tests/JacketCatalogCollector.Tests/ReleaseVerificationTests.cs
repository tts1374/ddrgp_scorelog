using System.Text.Json;
using System.Text.Json.Nodes;

namespace JacketCatalogCollector.Tests;

public sealed class ReleaseVerificationTests
{
    private const string MasterVersion = "master-v1";
    private static readonly string[] Commands = ["validate-bind-inputs", "bind-master", "release-pair"];

    [Theory]
    [InlineData("uncollected", 2, "blocked", 1)]
    [InlineData("unreviewed", 4, "blocked", 2)]
    [InlineData("near_m7_missing", 3, "blocked", 3)]
    [InlineData("near_m7_missing", null, "unavailable", 3)]
    [InlineData("near_m7_missing", 0, "unavailable", 3)]
    public async Task PrerequisitesBlockVerificationAndIdentifyTheReturnStep(
        string condition, int? count, string status, int tab)
    {
        using var fixture = new ReleaseFixture();
        var model = fixture.CreateModel(Projection(fixture.Paths, json =>
        {
            json["release_readiness"]![condition]!["count"] = count;
            json["release_readiness"]![condition]!["status"] = status;
            if (status == "unavailable")
            {
                json["near_jacket_inventory"]!["status"] = "unavailable";
                json["near_jacket_inventory"]!["reason"] = "invalid_confirmed_feature";
            }
        }));
        await model.LoadProjectionAsync();

        Assert.False(model.CanVerifyRelease);
        var metric = model.ReleaseMetrics[tab - 1];
        Assert.Equal(tab, metric.TabIndex);
        Assert.EndsWith(" ↗", metric.Link);
        if (status == "unavailable")
        {
            Assert.Equal("確定ジャケットの feature を読み取れません。", metric.Note);
        }
        await model.VerifyReleaseAsync();
        Assert.Empty(fixture.Requests);
    }

    [Theory]
    [InlineData(0, "exit")]
    [InlineData(1, "exit")]
    [InlineData(2, "exit")]
    [InlineData(0, "invalid_json")]
    [InlineData(0, "source_catalog")]
    [InlineData(0, "catalog_schema_version")]
    [InlineData(0, "source_master_version")]
    [InlineData(0, "target_master_version")]
    [InlineData(1, "source_catalog")]
    [InlineData(1, "output_catalog")]
    [InlineData(1, "master_version")]
    [InlineData(1, "preserved_result_text_feature_count")]
    [InlineData(2, "catalog_identity")]
    [InlineData(2, "catalog_master_version")]
    [InlineData(2, "master_version")]
    public async Task FailedStageStopsTheSequence(int failedIndex, string problem)
    {
        using var fixture = new ReleaseFixture();
        fixture.Reply = (request, reply) => Command(request) != Commands[failedIndex] ? reply : problem switch
        {
            "exit" => new ProcessResult(7, reply.StandardOutput, "fixture error"),
            "invalid_json" => new ProcessResult(0, "{", ""),
            _ => ReplaceField(reply, problem, problem == "source_master_version" ? null : "wrong"),
        };
        var model = fixture.CreateModel(Projection(fixture.Paths));
        await model.LoadProjectionAsync();
        await model.VerifyReleaseAsync();

        Assert.Equal(ReleaseVerificationState.Failed, model.ReleaseState);
        Assert.Equal("失敗", model.ReleaseRailStatus);
        Assert.Equal(Commands.Take(failedIndex + 1), fixture.Requests.Select(Command));
        Assert.All(model.ReleaseStages.Take(failedIndex), stage =>
            Assert.Equal(ReleaseVerificationState.Passed, stage.State));
        Assert.All(model.ReleaseStages.Skip(failedIndex + 1), stage =>
            Assert.Equal(ReleaseVerificationState.NotRun, stage.State));
        var failed = model.ReleaseStages[failedIndex];
        Assert.Equal(ReleaseVerificationState.Failed, failed.State);
        Assert.Equal(problem == "exit" ? 7 : 0, failed.ExitCode);
        Assert.Contains(problem switch
        {
            "exit" => "fixture error",
            "invalid_json" => "JSON",
            _ => problem,
        }, failed.Detail);
    }

    [Fact]
    public async Task ChartlessGpSongFailsPreflightAndKeepsTheReason()
    {
        using var fixture = new ReleaseFixture();
        const string reason = "M4 master DB contains 1 GP-playable song(s) with zero charts: song-x '曲名'";
        fixture.Reply = (_, _) => new ProcessResult(1, "", $"Traceback\nValueError: {reason}\n");
        var model = fixture.CreateModel(Projection(fixture.Paths));
        await model.LoadProjectionAsync();
        var candidate = Path.Combine(fixture.Root, model.ReleaseCandidatePath);
        await model.VerifyReleaseAsync();

        Assert.Equal(ReleaseVerificationState.Failed, model.ReleaseState);
        Assert.Equal(Commands[0], Command(Assert.Single(fixture.Requests)));
        Assert.Equal(ReleaseVerificationState.Failed, model.ReleaseStages[0].State);
        Assert.Equal(1, model.ReleaseStages[0].ExitCode);
        Assert.Equal($"ValueError: {reason}", model.ReleaseStages[0].Detail);
        Assert.Contains(reason, model.ReleaseNotice);
        Assert.Null(model.ReleaseMasterVersion);
        Assert.False(File.Exists(candidate));
    }

    [Fact]
    public async Task PairFailureKeepsCandidateAndRetrySelectsTheFirstGap()
    {
        using var fixture = new ReleaseFixture();
        var existing = Path.Combine(fixture.Root, "databases", "jacket-catalog-release.next.sqlite");
        var later = Path.Combine(fixture.Root, "databases", "jacket-catalog-release.next-4.sqlite");
        File.WriteAllText(existing, "existing");
        File.WriteAllText(later, "later");
        var model = fixture.CreateModel(Projection(fixture.Paths));
        await model.LoadProjectionAsync();
        fixture.Reply = (request, receipt) => Command(request) == Commands[2]
            ? new ProcessResult(1, "", "master mismatch") : receipt;

        Assert.EndsWith("next-2.sqlite", model.ReleaseCandidatePath);
        await model.VerifyReleaseAsync();
        var failedCandidate = model.ReleaseCandidatePath;
        Assert.Equal("候補（未検証）", model.ReleaseCandidateLabel);
        Assert.Null(model.ReleaseMasterVersion);
        Assert.Contains("未検証のまま保持", model.ReleaseNotice);
        Assert.True(File.Exists(Path.Combine(fixture.Root, failedCandidate)));

        fixture.Reply = null;
        await model.VerifyReleaseAsync();
        Assert.Equal(ReleaseVerificationState.Passed, model.ReleaseState);
        Assert.EndsWith("next-3.sqlite", model.ReleaseCandidatePath);
        Assert.Equal(MasterVersion, model.ReleaseMasterVersion);
        Assert.Equal("existing", File.ReadAllText(existing));
        Assert.Equal("later", File.ReadAllText(later));
        Assert.True(File.Exists(Path.Combine(fixture.Root, failedCandidate)));
    }

    [Theory]
    [InlineData("master_hash", true)]
    [InlineData("catalog_created", true)]
    [InlineData("count", true)]
    [InlineData("read_failure", true)]
    [InlineData("master_path", true)]
    [InlineData("master_hash", false)]
    [InlineData("catalog_created", false)]
    [InlineData("count", false)]
    [InlineData("read_failure", false)]
    public async Task GateRequiresTheSameReadableInputsBeforeAndAfterTheCommands(string change, bool preflight)
    {
        using var fixture = new ReleaseFixture();
        var original = Projection(fixture.Paths);
        var changed = Projection(fixture.Paths, json =>
        {
            switch (change)
            {
                case "master_path": json["master"]!["path"] = fixture.Paths.MasterPath + ".other"; break;
                case "master_hash": json["master"]!["source_hash"] = "new-hash"; break;
                case "catalog_created": json["catalog"]!["created_at"] = "new-catalog"; break;
                case "count":
                    json["release_readiness"]!["unreviewed"]!["count"] = 1;
                    json["release_readiness"]!["unreviewed"]!["status"] = "blocked";
                    break;
            }
        });
        var model = fixture.CreateModel(original);
        fixture.Projection.Source = call => call == (preflight ? 2 : 3)
            ? change == "read_failure" ? throw new IOException("projection failed") : changed
            : original;
        await model.LoadProjectionAsync();
        await model.VerifyReleaseAsync();

        Assert.Equal(preflight ? 0 : 3, fixture.Requests.Count);
        Assert.Equal(ReleaseVerificationState.NotRun, model.ReleaseState);
        Assert.False(model.CanVerifyRelease);
        Assert.True(model.CanReloadAfterWrite);
        Assert.NotEmpty(model.ReleaseNotice);
        if (!preflight)
        {
            Assert.Equal("候補（未検証）", model.ReleaseCandidateLabel);
            Assert.All(model.ReleaseStages, stage => Assert.Equal(ReleaseVerificationState.Passed, stage.State));
        }
    }

    [Fact]
    public async Task BusyOperationsAreBlockedAndExternalChangesInvalidateTheSessionResult()
    {
        using var fixture = new ReleaseFixture();
        var original = Projection(fixture.Paths);
        var model = fixture.CreateModel(original);
        await model.LoadProjectionAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.BeforeReceipt = async request =>
        {
            if (Command(request) == Commands[0])
            {
                started.SetResult();
                await resume.Task;
            }
        };
        var verify = model.VerifyReleaseAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, fixture.Projection.Calls);
        Assert.Equal("検証中", model.ReleaseRailStatus);
        Assert.Equal(ReleaseVerificationState.Running, model.ReleaseStages[0].State);
        Assert.False(model.CanUpdateMaster);
        Assert.False(model.CanUpdateOfficialSnapshot);
        Assert.False(model.CanStartCollection);
        Assert.False(model.CanUseManualReviewActions);
        Assert.False(model.CanDeleteSelectedCollectionReference);
        Assert.False(model.CanRegisterResult);
        Assert.False(model.CanVerifyRelease);
        await Assert.ThrowsAsync<InvalidOperationException>(() => model.LoadProjectionAsync());
        await model.VerifyReleaseAsync();
        Assert.Single(fixture.Requests);
        resume.SetResult();
        await verify;

        Assert.Equal(3, fixture.Projection.Calls);
        Assert.Equal(ReleaseVerificationState.Passed, model.ReleaseState);
        Assert.Equal("完了", model.ReleaseRailStatus);
        Assert.Equal("候補（検証済み）", model.ReleaseCandidateLabel);
        await model.LoadProjectionAsync();
        Assert.Equal(ReleaseVerificationState.Passed, model.ReleaseState);
        fixture.Projection.Source = _ => Projection(fixture.Paths,
            json => json["review_references"]![0]!["revision"] = 2);
        await model.LoadProjectionAsync();
        Assert.Equal(ReleaseVerificationState.NotRun, model.ReleaseState);
        Assert.Equal("待機", model.ReleaseRailStatus);
        Assert.True(model.CanVerifyRelease);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealPythonPipelineChecksChartCoverageAndPreservesInputs(bool chartlessGpSong)
    {
        using var fixture = new ReleaseFixture();
        var repository = CollectorDatabasePaths.Resolve().RepositoryRoot;
        foreach (var directory in new[] { "master", "tools/vision_poc", "tools/ddrworld_snapshot_evaluation" })
        {
            var destination = Directory.CreateDirectory(Path.Combine(fixture.Root, directory));
            foreach (var file in Directory.EnumerateFiles(Path.Combine(repository, directory), "*.py"))
            {
                File.Copy(file, Path.Combine(destination.FullName, Path.GetFileName(file)));
            }
        }

        var runner = new ProcessRunner();
        var setup = await runner.RunAsync(new ProcessRequest("python", ["-X", "utf8", "-c", """
            import runpy
            import sqlite3
            import sys
            from contextlib import closing
            from pathlib import Path
            from tools.vision_poc import jacket_reference_catalog as catalog

            master = Path("databases/ddrgp-master.sqlite")
            source = Path("databases/jacket-catalog.sqlite")
            fixture = runpy.run_path(sys.argv[1])
            fixture["write_master"](master, [("song-1", "譜面のない曲", ""), ("song-2", "Beta", "Artist B")])
            with closing(sqlite3.connect(master)) as connection, connection:
                if sys.argv[2] == "chartless":
                    connection.execute("DELETE FROM charts WHERE song_id = 'song-1'")
                    connection.execute("UPDATE master_metadata SET value = '1' WHERE key = 'chart_count'")
                else:
                    connection.execute("UPDATE songs SET grand_prix_play_available = 0")
            catalog.create_catalog(source, master)
            with closing(sqlite3.connect(source)) as connection, connection:
                connection.execute("UPDATE catalog_metadata SET value = 'old' WHERE key = 'master_version'")
            """, Path.Combine(repository, "tests", "test_jacket_reference_catalog.py"),
            chartlessGpSong ? "chartless" : "complete"], fixture.Root), default);
        Assert.True(setup.ExitCode == 0, setup.StandardError);
        var sourceBytes = File.ReadAllBytes(fixture.Paths.CatalogPath);
        var masterBytes = File.ReadAllBytes(fixture.Paths.MasterPath);
        var service = new ReleaseVerificationService(runner, fixture.Paths);
        var existing = service.SelectCandidatePath();
        File.Copy(fixture.Paths.CatalogPath, existing);
        IProjectionService projection = chartlessGpSong
            ? new TrackingProjection { Source = _ => Projection(fixture.Paths) }
            : new ProjectionService(runner, new ProjectionJsonLoader(), fixture.Root);
        var model = new MainViewModel(new ReleaseMaster(), projection, databasePaths: fixture.Paths,
            officialJacketSnapshotService: new NoSnapshot(), releaseVerificationService: service);

        await model.LoadProjectionAsync();
        Assert.True(model.CanVerifyRelease, model.StatusMessage);
        await model.VerifyReleaseAsync();

        Assert.EndsWith("next-2.sqlite", model.ReleaseCandidatePath);
        var candidate = Path.Combine(fixture.Root, model.ReleaseCandidatePath);
        if (chartlessGpSong)
        {
            Assert.Equal(ReleaseVerificationState.Failed, model.ReleaseState);
            Assert.Equal(1, model.ReleaseStages[0].ExitCode);
            Assert.Contains("1 GP-playable song(s) with zero charts: song-1 '譜面のない曲'", model.ReleaseNotice);
            Assert.Null(model.ReleaseMasterVersion);
            Assert.False(File.Exists(candidate));
        }
        else
        {
            Assert.True(model.ReleaseState == ReleaseVerificationState.Passed, model.ReleaseNotice);
            Assert.All(model.ReleaseStages, stage => Assert.Equal(0, stage.ExitCode));
            Assert.Equal(MasterVersion, model.ReleaseMasterVersion);
            Assert.NotEqual(sourceBytes, File.ReadAllBytes(candidate));
        }
        Assert.Equal(sourceBytes, File.ReadAllBytes(fixture.Paths.CatalogPath));
        Assert.Equal(sourceBytes, File.ReadAllBytes(existing));
        Assert.Equal(masterBytes, File.ReadAllBytes(fixture.Paths.MasterPath));
    }

    internal static ReviewProjection Projection(CollectorDatabasePaths paths, Action<JsonObject>? edit = null)
    {
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "current.json")))!
            .AsObject();
        json["master"]!["path"] = paths.MasterPath;
        json["catalog"]!["path"] = paths.CatalogPath;
        json["master"]!["master_version"] = MasterVersion;
        edit?.Invoke(json);
        return json.Deserialize<ReviewProjection>()!;
    }

    internal static string Command(ProcessRequest request) => request.Arguments[4];

    internal static ProcessResult Receipt(ProcessRequest request, CollectorDatabasePaths paths)
    {
        var args = request.Arguments;
        object payload = Command(request) switch
        {
            "validate-bind-inputs" => new
            {
                source_catalog = paths.CatalogPath, catalog_schema_version = 1,
                source_master_version = "", target_master_version = MasterVersion,
            },
            "bind-master" => new
            {
                source_catalog = paths.CatalogPath, catalog_schema_version = 1,
                output_catalog = Path.GetFullPath(args[Array.IndexOf(args.ToArray(), "--output-catalog") + 1], paths.RepositoryRoot),
                master_version = MasterVersion, preserved_result_text_feature_count = 0,
            },
            "release-pair" => new
            {
                catalog_identity = "ddrgp-local-jacket-reference-catalog", catalog_schema_version = 1,
                catalog_master_version = MasterVersion, master_version = MasterVersion,
            },
            _ => throw new ArgumentOutOfRangeException(nameof(request)),
        };
        return new ProcessResult(0, JsonSerializer.Serialize(payload), "");
    }

    private static ProcessResult ReplaceField(ProcessResult reply, string key, string? value)
    {
        var json = JsonNode.Parse(reply.StandardOutput)!.AsObject();
        json[key] = value;
        return reply with { StandardOutput = json.ToJsonString() };
    }

    private sealed class ReleaseFixture : IDisposable
    {
        public string Root { get; } = Path.Combine(
            CollectorDatabasePaths.Resolve().RepositoryRoot, "tmp", $"issue-323-test-{Guid.NewGuid():N}");
        public CollectorDatabasePaths Paths { get; }
        public TrackingProjection Projection { get; } = new();
        public List<ProcessRequest> Requests { get; } = [];
        public Func<ProcessRequest, ProcessResult, ProcessResult>? Reply { get; set; }
        public Func<ProcessRequest, Task>? BeforeReceipt { get; set; }

        public ReleaseFixture()
        {
            Paths = CollectorDatabasePaths.FromRepositoryRoot(Root);
            Directory.CreateDirectory(Path.Combine(Root, "databases"));
        }

        public MainViewModel CreateModel(ReviewProjection projection)
        {
            Projection.Source = _ => projection;
            var runner = new StubProcessRunner(async (request, _) =>
            {
                Requests.Add(request);
                Assert.Equal(Root, request.WorkingDirectory);
                Assert.Equal("python", request.FileName);
                if (BeforeReceipt is not null)
                {
                    await BeforeReceipt(request);
                }
                var receipt = Receipt(request, Paths);
                var reply = Reply?.Invoke(request, receipt) ?? receipt;
                if (Command(request) == Commands[1] && reply.ExitCode == 0)
                {
                    var output = JsonNode.Parse(receipt.StandardOutput)!["output_catalog"]!.GetValue<string>();
                    using var file = new FileStream(output, FileMode.CreateNew);
                }
                return reply;
            });
            return new MainViewModel(new ReleaseMaster(), Projection, databasePaths: Paths,
                officialJacketSnapshotService: new NoSnapshot(),
                releaseVerificationService: new ReleaseVerificationService(runner, Paths));
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed class TrackingProjection : IProjectionService
    {
        public int Calls { get; private set; }
        public Func<int, ReviewProjection> Source { get; set; } = null!;

        public Task<ReviewProjection> LoadAsync(string master, string catalog, CancellationToken token) =>
            Task.FromResult(Source(++Calls));
    }

    private sealed class ReleaseMaster : IMasterUpdateService
    {
        public Task<MasterSummary> InspectAsync(string path, CancellationToken token) =>
            Task.FromResult(new MasterSummary(MasterVersion, "abc123", 2, 2, 2));

        public Task<MasterUpdateResult> UpdateAsync(string path, CancellationToken token) =>
            throw new NotSupportedException();
    }

    private sealed class NoSnapshot : IOfficialJacketSnapshotService
    {
        public Task<OfficialJacketSnapshotMetadata?> LoadAsync(CancellationToken token) =>
            Task.FromResult<OfficialJacketSnapshotMetadata?>(null);

        public Task<OfficialJacketSnapshotUpdateResult> UpdateAsync(
            IProgress<OfficialJacketSnapshotProgress>? progress, CancellationToken token,
            bool fullRefresh = false) =>
            throw new NotSupportedException();
    }
}
