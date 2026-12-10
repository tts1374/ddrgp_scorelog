using System.Security.Cryptography;
using System.Text;

namespace JacketCatalogCollector.Tests;

public sealed class MasterUpdateServiceTests : IDisposable
{
    internal static UnregisteredSongReport ReviewReport() => new(1,
        [new("Fixture new song", "Artist", "song_1111111111111111", "DDR WORLD", "DDR WORLD", "128", "",
            ["アーケード表"], true, false, [], "new", "新曲として仮選択"),
         new("Fixture alias", "Artist", "song_2222222222222222", "DDR WORLD", "DDR WORLD", "160", "",
            ["未掲載"], false, false,
            [new("song_0000000000000001", [new("Existing", "Artist")], "曲名が類似")], null, "登録方法を選択")],
        [new("song_0000000000000001", [new("Existing", "Artist")]),
         new("song_0000000000000002", [new("Other", "Artist")])]);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ValidReportReturnsReviewWithoutPublishingOrChangingTarget(bool existing)
    {
        var target = Path.Combine(root, "master.sqlite");
        if (existing) File.WriteAllText(target, "existing");
        var runner = new StubProcessRunner((request, _) =>
        {
            if (request.Arguments.Contains("master.inspect"))
                return Task.FromResult(new ProcessResult(0, SummaryJson("master-v1"), ""));
            var report = request.Arguments[Array.IndexOf(request.Arguments.ToArray(), "--unregistered-report") + 1];
            File.WriteAllText(report, System.Text.Json.JsonSerializer.Serialize(ReviewReport(), MasterUpdateService.RegistryJsonOptions));
            return Task.FromResult(new ProcessResult(1, "", "review required"));
        });
        var service = new MasterUpdateService(runner, new FailIfCalledPublisher(), root);
        var result = await service.UpdateAsync(target, CancellationToken.None);
        Assert.Equal(2, result.UnregisteredReport!.Songs.Length);
        Assert.Null(result.After);
        if (existing) Assert.Equal("existing", File.ReadAllText(target));
        else Assert.False(File.Exists(target));
        var reportPath = runner.Requests[^1].Arguments[^3];
        Assert.False(File.Exists(reportPath));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{\"schema_version\":1,\"songs\":[],\"existing_songs\":[]}")]
    [InlineData("{\"schema_version\":1,\"songs\":[{}],\"existing_songs\":[]}")]
    public async Task InvalidReportRemainsAnError(string json)
    {
        var runner = new StubProcessRunner((request, _) =>
        {
            File.WriteAllText(request.Arguments[^3], json);
            return Task.FromResult(new ProcessResult(1, "", "failure"));
        });
        var service = new MasterUpdateService(runner, new FailIfCalledPublisher(), root);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateAsync(Path.Combine(root, "master.sqlite"), CancellationToken.None));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegistrationUsesPythonAndCleansDecisionInput(bool failure)
    {
        var runner = new StubProcessRunner((request, _) =>
        {
            Assert.Equal("master.identity_registry", request.Arguments[3]);
            Assert.Equal("register", request.Arguments[4]);
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(request.Arguments[^1]));
            Assert.Equal("alias", json.RootElement[0].GetProperty("mode").GetString());
            Assert.Equal("song_0000000000000001", json.RootElement[0].GetProperty("target_song_id").GetString());
            return Task.FromResult(new ProcessResult(failure ? 1 : 0, "{\"registered_count\":1}", "invalid decision"));
        });
        var service = new MasterUpdateService(runner, new FailIfCalledPublisher(), root);
        RegistryDecision[] decisions = [new("Alias", "Artist", "song_1111111111111111", "alias", "song_0000000000000001")];
        if (failure) await Assert.ThrowsAsync<InvalidOperationException>(() => service.RegisterAsync(decisions, CancellationToken.None));
        else await service.RegisterAsync(decisions, CancellationToken.None);
        Assert.False(File.Exists(runner.Requests[0].Arguments[^1]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegistrationAndBuildCancellationRestoresRegistryAndMaster(bool cancelDuringRegistration)
    {
        Directory.CreateDirectory(Path.Combine(root, "master"));
        var registry = Path.Combine(root, "master", "song_identity_registry.json");
        File.WriteAllText(registry, "original registry");
        var target = Path.Combine(root, "master.sqlite");
        File.WriteAllText(target, "original master");
        var runner = new StubProcessRunner((request, _) =>
        {
            if (request.Arguments.Contains("master.identity_registry"))
            {
                File.WriteAllText(registry, "registered");
                if (cancelDuringRegistration) throw new OperationCanceledException();
                return Task.FromResult(new ProcessResult(0, "{\"registered_count\":1}", ""));
            }
            if (request.Arguments.Contains("master.inspect"))
                return Task.FromResult(new ProcessResult(0, SummaryJson("master-v1"), ""));
            throw new OperationCanceledException();
        });
        var service = new MasterUpdateService(runner, new FailIfCalledPublisher(), root);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RegisterAndUpdateAsync(target,
            [new("New", "A", "song_1111111111111111", "new", null)], CancellationToken.None));
        Assert.Equal("original registry", File.ReadAllText(registry));
        Assert.Equal("original master", File.ReadAllText(target));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(root, "master"), "*.restore-*"));
    }
    private readonly string root = Path.Combine(Path.GetTempPath(), "collector-tests-" + Guid.NewGuid().ToString("N"));

    public MasterUpdateServiceTests() => Directory.CreateDirectory(root);

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public async Task PublishesOnlyAnInspectedStagingDatabaseAndCleansTemporaryFiles()
    {
        var target = Path.Combine(root, "new-parent", "master.sqlite");
        var runner = SuccessfulRunner();
        var service = new MasterUpdateService(runner, new AtomicMasterPublisher(), root);

        var result = await service.UpdateAsync(target, CancellationToken.None);

        Assert.NotNull(result.After);
        Assert.Equal("master-v2", result.After.MasterVersion);
        Assert.Contains("GP review song", result.After.AcHistoryReport);
        Assert.DoesNotContain("AC folder song", result.After.AcHistoryReport);
        Assert.DoesNotContain("Added GP song", result.After.AcHistoryReport);
        Assert.Equal("2026-07-19T01:00:00+00:00", result.After.GeneratedAt);
        Assert.Equal("staged-master", File.ReadAllText(target));
        Assert.Equal(2, runner.Requests.Count);
        Assert.All(
            runner.Requests,
            request => Assert.Equal(["-X", "utf8", "-m"], request.Arguments.Take(3)));
        Assert.All(
            runner.Requests.SelectMany(request => request.Arguments)
                .Where(argument => argument.Contains("ddrgp-jacket-collector-", StringComparison.Ordinal)),
            path => Assert.False(Directory.Exists(Path.GetDirectoryName(path))));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(target)!, "*.publish-*"));
    }

    [Fact]
    public async Task ReplacesExplicitZeroBytePlaceholderOnlyAfterInspection()
    {
        var target = Path.Combine(root, "placeholder.sqlite");
        File.WriteAllBytes(target, []);
        var runner = SuccessfulRunner();
        var service = new MasterUpdateService(runner, new AtomicMasterPublisher(), root);

        await service.UpdateAsync(target, CancellationToken.None);

        Assert.Equal("staged-master", File.ReadAllText(target));
        Assert.Equal(2, runner.Requests.Count);
    }

    [Fact]
    public async Task ReplacesCompatibleExistingTargetAfterSuccessfulBuildAndInspection()
    {
        var target = Path.Combine(root, "existing.sqlite");
        File.WriteAllText(target, "existing-master");
        var runner = SuccessfulRunner(includeExistingInspection: true);
        var service = new MasterUpdateService(runner, new AtomicMasterPublisher(), root);

        var result = await service.UpdateAsync(target, CancellationToken.None);

        Assert.Equal("master-v1", result.Before!.MasterVersion);
        Assert.NotNull(result.After);
        Assert.Equal("master-v2", result.After.MasterVersion);
        Assert.Equal("staged-master", File.ReadAllText(target));
        Assert.Equal(3, runner.Requests.Count);
        Assert.Contains("Added GP song", result.After.AcHistoryReport);
        Assert.DoesNotContain("GP review song", result.After.AcHistoryReport);
        Assert.Contains("--previous-master", runner.Requests[^1].Arguments);
        Assert.Equal(target, runner.Requests[^1].Arguments[^1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BuildFailurePreservesMissingOrExistingTarget(bool existingZeroByte)
    {
        var target = Path.Combine(root, Guid.NewGuid().ToString("N"), "master.sqlite");
        if (existingZeroByte)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, []);
        }
        var runner = new StubProcessRunner((_, _) => Task.FromResult(new ProcessResult(1, "", "download failed")));
        var service = new MasterUpdateService(runner, new AtomicMasterPublisher(), root);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.UpdateAsync(target, CancellationToken.None));

        Assert.Equal(existingZeroByte, File.Exists(target));
        if (existingZeroByte)
        {
            Assert.Equal(0, new FileInfo(target).Length);
        }
        else
        {
            Assert.False(Directory.Exists(Path.GetDirectoryName(target)!));
        }
    }

    [Fact]
    public async Task IncompatibleExistingFileIsRejectedBeforeBuild()
    {
        var target = Path.Combine(root, "invalid.sqlite");
        File.WriteAllText(target, "not sqlite");
        var before = Hash(target);
        var runner = new StubProcessRunner((request, _) => Task.FromResult(
            request.Arguments.Contains("master.inspect")
                ? new ProcessResult(1, "", "invalid schema")
                : throw new Xunit.Sdk.XunitException("build must not start")));
        var service = new MasterUpdateService(runner, new AtomicMasterPublisher(), root);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.UpdateAsync(target, CancellationToken.None));

        Assert.Equal(before, Hash(target));
        Assert.Single(runner.Requests);
    }

    [Fact]
    public async Task CompatibleExistingTargetSurvivesBuildFailure()
    {
        var target = Path.Combine(root, "compatible.sqlite");
        File.WriteAllText(target, "existing-master");
        var before = Hash(target);
        var call = 0;
        var runner = new StubProcessRunner((_, _) => Task.FromResult(
            ++call == 1
                ? new ProcessResult(0, SummaryJson("master-v1"), "")
                : new ProcessResult(1, "", "build failed")));
        var service = new MasterUpdateService(runner, new AtomicMasterPublisher(), root);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.UpdateAsync(target, CancellationToken.None));

        Assert.Equal(before, Hash(target));
        Assert.Equal(2, runner.Requests.Count);
    }

    [Theory]
    [InlineData("new")]
    [InlineData("zero")]
    [InlineData("existing")]
    public async Task StagingInspectionFailurePreservesEveryTargetState(string state)
    {
        var target = Path.Combine(root, state, "master.sqlite");
        string? before = null;
        if (state != "new")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, state == "zero" ? "" : "existing-master");
            before = Hash(target);
        }
        var inspectionCount = 0;
        var runner = new StubProcessRunner((request, _) =>
        {
            if (request.Arguments.Contains("master.inspect"))
            {
                inspectionCount++;
                if (state == "existing" && inspectionCount == 1)
                {
                    return Task.FromResult(new ProcessResult(0, SummaryJson("master-v1"), ""));
                }
                return Task.FromResult(new ProcessResult(1, "", "inspection failed"));
            }
            File.WriteAllText(request.Arguments[^1], "staged-master");
            return Task.FromResult(new ProcessResult(0, "built", ""));
        });
        var service = new MasterUpdateService(runner, new AtomicMasterPublisher(), root);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.UpdateAsync(target, CancellationToken.None));

        if (state == "new")
        {
            Assert.False(File.Exists(target));
            Assert.False(Directory.Exists(Path.GetDirectoryName(target)!));
        }
        else
        {
            Assert.Equal(before, Hash(target));
        }
    }

    [Fact]
    public async Task BuildCancellationLeavesNewTargetAndParentAbsent()
    {
        var target = Path.Combine(root, "cancel", "master.sqlite");
        var runner = new StubProcessRunner((_, _) => Task.FromException<ProcessResult>(
            new OperationCanceledException()));
        var service = new MasterUpdateService(runner, new AtomicMasterPublisher(), root);

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => service.UpdateAsync(target, CancellationToken.None));

        Assert.False(File.Exists(target));
        Assert.False(Directory.Exists(Path.GetDirectoryName(target)!));
    }

    [Fact]
    public async Task InspectionCancellationDoesNotPublishOrChangeExistingTarget()
    {
        var target = Path.Combine(root, "master.sqlite");
        File.WriteAllText(target, "existing-master");
        var before = Hash(target);
        var call = 0;
        var runner = new StubProcessRunner((request, _) =>
        {
            call++;
            if (call == 1)
            {
                return Task.FromResult(new ProcessResult(0, SummaryJson("master-v1"), ""));
            }
            if (request.Arguments.Contains("master"))
            {
                var output = request.Arguments[^1];
                File.WriteAllText(output, "staged-master");
                return Task.FromResult(new ProcessResult(0, "built", ""));
            }
            throw new OperationCanceledException();
        });
        var service = new MasterUpdateService(runner, new AtomicMasterPublisher(), root);

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => service.UpdateAsync(target, CancellationToken.None));

        Assert.Equal(before, Hash(target));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationAfterSuccessfulStagingInspectionDoesNotPublish(
        bool existingTarget)
    {
        var target = existingTarget
            ? Path.Combine(root, "cancel-before-publish.sqlite")
            : Path.Combine(root, "new-cancel-parent", "master.sqlite");
        string? before = null;
        if (existingTarget)
        {
            File.WriteAllText(target, "existing-master");
            before = Hash(target);
        }
        using var cancellation = new CancellationTokenSource();
        var inspectionCount = 0;
        var runner = new StubProcessRunner((request, _) =>
        {
            if (request.Arguments.Contains("master.inspect"))
            {
                inspectionCount++;
                var stagingInspection = inspectionCount == (existingTarget ? 2 : 1);
                if (stagingInspection)
                {
                    cancellation.Cancel();
                }
                return Task.FromResult(new ProcessResult(
                    0,
                    SummaryJson(stagingInspection ? "master-v2" : "master-v1"),
                    ""));
            }
            File.WriteAllText(request.Arguments[^1], "staged-master");
            return Task.FromResult(new ProcessResult(0, "built", ""));
        });
        var service = new MasterUpdateService(runner, new FailIfCalledPublisher(), root);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.UpdateAsync(target, cancellation.Token));

        if (existingTarget)
        {
            Assert.Equal(before, Hash(target));
            Assert.Equal(2, inspectionCount);
        }
        else
        {
            Assert.False(File.Exists(target));
            Assert.False(Directory.Exists(Path.GetDirectoryName(target)!));
            Assert.Equal(1, inspectionCount);
        }
    }

    [Fact]
    public async Task PublishFailurePreservesExistingTargetAndCleansPublishFile()
    {
        var target = Path.Combine(root, "master.sqlite");
        File.WriteAllText(target, "existing-master");
        var before = Hash(target);
        var service = new MasterUpdateService(
            SuccessfulRunner(includeExistingInspection: true),
            new FailingPublisher(),
            root);

        await Assert.ThrowsAsync<IOException>(() => service.UpdateAsync(target, CancellationToken.None));

        Assert.Equal(before, Hash(target));
        Assert.Empty(Directory.EnumerateFiles(root, "*.publish-*"));
    }

    [Fact]
    public async Task PublishFailureRemovesEntireNewParentChain()
    {
        var target = Path.Combine(root, "new", "nested", "master.sqlite");
        var service = new MasterUpdateService(SuccessfulRunner(), new FailingPublisher(), root);

        await Assert.ThrowsAsync<IOException>(() => service.UpdateAsync(target, CancellationToken.None));

        Assert.False(Directory.Exists(Path.Combine(root, "new")));
        Assert.False(File.Exists(target));
    }

    private StubProcessRunner SuccessfulRunner(bool includeExistingInspection = false)
    {
        var inspectionCount = 0;
        return new StubProcessRunner((request, _) =>
        {
            if (request.Arguments.Contains("master.inspect"))
            {
                inspectionCount++;
                return Task.FromResult(new ProcessResult(
                    0,
                    SummaryJson(includeExistingInspection && inspectionCount == 1 ? "master-v1" : "master-v2"),
                    ""));
            }
            var output = request.Arguments[^1];
            File.WriteAllText(output, "staged-master");
            return Task.FromResult(new ProcessResult(0, "built", ""));
        });
    }

    private static string SummaryJson(string version) => $$"""
        {"master_version":"{{version}}","source_hash":"hash-{{version}}","song_count":10,"chart_count":20,"grand_prix_play_available_song_count":"8","added_gp_song_count":2,"generated_at":"2026-07-19T01:00:00+00:00",
        "ac_history":[{"title":"AC folder song","artist":"Artist","status":"classified","flare_category":"CLASSIC","reason":"AC folder"}],
        "gp_folder_ac_history":[{"title":"GP review song","artist":"Artist","status":"unresolved","flare_category":null,"reason":"Unknown audio history"}],
        "added_song_ac_history":[{"title":"Added GP song","artist":"Artist","status":"confirmed_no_ac","flare_category":null,"reason":"Confirmed CS version"}]}
        """;

    private static string Hash(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private sealed class FailingPublisher : IMasterPublisher
    {
        public void Publish(string stagedPath, string targetPath) => throw new IOException("publish failed");
    }

    private sealed class FailIfCalledPublisher : IMasterPublisher
    {
        public void Publish(string stagedPath, string targetPath) =>
            throw new Xunit.Sdk.XunitException("Publish must not run after cancellation.");
    }
}
