using System.Text.Json;
using System.IO;

namespace JacketCatalogCollector;

public sealed record MasterSummary(
    string MasterVersion,
    string SourceHash,
    int SongCount,
    int ChartCount,
    int GrandPrixSongCount,
    string GeneratedAt = "",
    string AcHistoryReport = "",
    int? AddedGpSongCount = null);

public sealed record MasterUpdateResult(MasterSummary? Before, MasterSummary? After,
    UnregisteredSongReport? UnregisteredReport = null);

public sealed class RegistryUpdatedException(int count, Exception inner) : InvalidOperationException(
    $"登録簿には {count} 曲追記済みです。マスタ更新を再実行してください: {inner.Message}", inner)
{
    public int RegisteredCount { get; } = count;
}

public interface IMasterUpdateService
{
    Task<MasterSummary> InspectAsync(string path, CancellationToken cancellationToken);
    Task<MasterUpdateResult> UpdateAsync(string targetPath, CancellationToken cancellationToken);
    Task RegisterAsync(RegistryDecision[] decisions, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Registry registration is unavailable.");
    async Task<MasterUpdateResult> RegisterAndUpdateAsync(string targetPath, RegistryDecision[] decisions, CancellationToken cancellationToken)
    {
        await RegisterAsync(decisions, cancellationToken);
        return await UpdateAsync(targetPath, cancellationToken);
    }
}

public interface IMasterPublisher
{
    void Publish(string stagedPath, string targetPath);
}

public sealed class AtomicMasterPublisher : IMasterPublisher
{
    public void Publish(string stagedPath, string targetPath)
    {
        var publishPath = targetPath + ".publish-" + Guid.NewGuid().ToString("N");
        try
        {
            File.Copy(stagedPath, publishPath, overwrite: false);
            File.Move(publishPath, targetPath, overwrite: true);
        }
        finally
        {
            File.Delete(publishPath);
        }
    }
}

public sealed class MasterUpdateService(
    IProcessRunner processRunner,
    IMasterPublisher publisher,
    string repositoryRoot,
    string pythonExecutable = "python") : IMasterUpdateService
{
    public async Task<MasterUpdateResult> UpdateAsync(
        string targetPath,
        CancellationToken cancellationToken)
    {
        var fullTarget = Path.GetFullPath(targetPath);
        if (Directory.Exists(fullTarget))
        {
            throw new InvalidOperationException("Master target must not be a directory.");
        }

        MasterSummary? before = null;
        if (File.Exists(fullTarget) && new FileInfo(fullTarget).Length > 0)
        {
            before = await InspectAsync(fullTarget, cancellationToken);
        }

        var stagingDirectory = Path.Combine(
            Path.GetTempPath(),
            "ddrgp-jacket-collector-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDirectory);
        var stagedPath = Path.Combine(stagingDirectory, "master.sqlite");
        var reportPath = Path.Combine(stagingDirectory, "unregistered.json");
        var targetParent = Path.GetDirectoryName(fullTarget)
            ?? throw new InvalidOperationException("Master target must have a parent directory.");
        var existingParent = FindExistingParent(targetParent);
        try
        {
            var buildResult = await processRunner.RunAsync(
                new ProcessRequest(
                    pythonExecutable,
                    ["-X", "utf8", "-m", "master", "--unregistered-report", reportPath, "--output", stagedPath],
                    repositoryRoot),
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (buildResult.ExitCode != 0 && File.Exists(reportPath))
            {
                var report = ReadUnregisteredReport(reportPath);
                return new MasterUpdateResult(before, null, report);
            }
            EnsureSuccess(buildResult, "Master build");
            if (!File.Exists(stagedPath))
            {
                throw new InvalidOperationException("Master build did not create the staging database.");
            }

            var after = await InspectCoreAsync(stagedPath, cancellationToken, before is null ? null : fullTarget);
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(targetParent);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                publisher.Publish(stagedPath, fullTarget);
            }
            catch
            {
                RemoveNewEmptyParents(targetParent, existingParent);
                throw;
            }
            return new MasterUpdateResult(before, after);
        }
        finally
        {
            Directory.Delete(stagingDirectory, recursive: true);
            RemoveNewEmptyParents(targetParent, existingParent);
        }
    }

    public Task<MasterSummary> InspectAsync(string path, CancellationToken cancellationToken) =>
        InspectCoreAsync(path, cancellationToken, null);

    internal static readonly JsonSerializerOptions RegistryJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
    };

    private static UnregisteredSongReport ReadUnregisteredReport(string path)
    {
        try
        {
            var report = JsonSerializer.Deserialize<UnregisteredSongReport>(
                File.ReadAllText(path), RegistryJsonOptions);
            static bool Id(string? value) => value is not null &&
                System.Text.RegularExpressions.Regex.IsMatch(value, "^song_[0-9a-f]{16}$");
            static bool Presentations(RegistryPresentation[]? values) => values is { Length: > 0 } &&
                values.All(p => p is not null && !string.IsNullOrWhiteSpace(p.Title) && p.Artist is not null);
            if (report is null || report.SchemaVersion != 1 || report.Songs is not { Length: > 0 } ||
                report.ExistingSongs is null || report.ExistingSongs.Any(s => s is null || !Id(s.SongId) || !Presentations(s.Presentations)) ||
                report.Songs.Any(s => s is null || string.IsNullOrWhiteSpace(s.Title) || s.Artist is null ||
                    !Id(s.CandidateSongId) || s.Version is null || s.SourceVersion is null || s.Bpm is null || s.Availability is null ||
                    s.OfficialSlots is not { Length: > 0 } || s.OfficialSlots.Any(string.IsNullOrWhiteSpace) ||
                    s.SimilarExistingSongs is null || s.SimilarExistingSongs.Any(c => c is null || !Id(c.SongId) || !Presentations(c.Presentations) || string.IsNullOrWhiteSpace(c.Reason)) ||
                    s.RecommendationHint is null || s.RecommendedMode is not (null or "new") ||
                    s.RecommendedMode == "new" && (!s.OfficialExactMatch || s.SimilarExistingSongs.Length > 0)))
                throw new JsonException("Invalid unregistered report fields.");
            return report;
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException("Master build returned an invalid unregistered report.", exception);
        }
    }

    public async Task RegisterAsync(RegistryDecision[] decisions, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(Path.GetTempPath(), "ddrgp-registry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var input = Path.Combine(directory, "decisions.json");
            await File.WriteAllTextAsync(input, JsonSerializer.Serialize(decisions, RegistryJsonOptions), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var result = await processRunner.RunAsync(new ProcessRequest(pythonExecutable,
                ["-X", "utf8", "-m", "master.identity_registry", "register", "--input", input], repositoryRoot), cancellationToken);
            EnsureSuccess(result, "Registry registration");
            try
            {
                using var receipt = JsonDocument.Parse(result.StandardOutput);
                if (receipt.RootElement.GetProperty("registered_count").GetInt32() != decisions.Length)
                    throw new JsonException("Registration count differs from the decision batch.");
            }
            catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
            {
                throw new InvalidOperationException("Registry registration returned an invalid receipt. 登録簿の状態を確認してください。", exception);
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    public async Task<MasterUpdateResult> RegisterAndUpdateAsync(
        string targetPath, RegistryDecision[] decisions, CancellationToken cancellationToken)
    {
        var registry = Path.Combine(repositoryRoot, "master", "song_identity_registry.json");
        var original = await File.ReadAllBytesAsync(registry, cancellationToken);
        var registered = false;
        try
        {
            await RegisterAsync(decisions, cancellationToken);
            registered = true;
            return await UpdateAsync(targetPath, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // The build publishes only after its final cancellation check. Restore the
            // registry bytes as well when this explicit operation is cancelled.
            var restore = registry + ".restore-" + Guid.NewGuid().ToString("N");
            try
            {
                await File.WriteAllBytesAsync(restore, original, CancellationToken.None);
                File.Move(restore, registry, overwrite: true);
            }
            finally { File.Delete(restore); }
            throw;
        }
        catch (Exception exception) when (registered)
        {
            throw new RegistryUpdatedException(decisions.Length, exception);
        }
    }

    private async Task<MasterSummary> InspectCoreAsync(
        string path, CancellationToken cancellationToken, string? previousMaster)
    {
        var fullPath = Path.GetFullPath(path);
        if (Directory.Exists(fullPath))
        {
            throw new InvalidOperationException("Master target must not be a directory.");
        }
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("Master database does not exist.", fullPath);
        }
        var result = await processRunner.RunAsync(
            new ProcessRequest(
                pythonExecutable,
                previousMaster is null
                    ? ["-X", "utf8", "-m", "master.inspect", fullPath]
                    : ["-X", "utf8", "-m", "master.inspect", fullPath, "--previous-master", previousMaster],
                repositoryRoot),
            cancellationToken);
        EnsureSuccess(result, "Master inspection");
        try
        {
            using var document = JsonDocument.Parse(result.StandardOutput);
            var root = document.RootElement;
            return new MasterSummary(
                RequiredString(root, "master_version"),
                RequiredString(root, "source_hash"),
                root.GetProperty("song_count").GetInt32(),
                root.GetProperty("chart_count").GetInt32(),
                ParseRequiredCount(root, "grand_prix_play_available_song_count"),
                RequiredString(root, "generated_at"),
                root.TryGetProperty(previousMaster is null ? "gp_folder_ac_history" : "added_song_ac_history", out var history) && history.ValueKind == JsonValueKind.Array
                    ? string.Join("\n", history.EnumerateArray()
                        .Select(row => $"{row.GetProperty("title").GetString()} / {row.GetProperty("artist").GetString()}: " +
                            $"{row.GetProperty("status").GetString()} {row.GetProperty("flare_category").GetString()} " +
                            $"({row.GetProperty("reason").GetString()})"))
                    : "",
                previousMaster is null ? null : ParseRequiredCount(root, "added_gp_song_count"));
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
        {
            throw new InvalidOperationException("Master inspection returned invalid JSON.", exception);
        }
    }

    private static int ParseRequiredCount(JsonElement root, string name)
    {
        var value = root.GetProperty(name);
        return value.ValueKind switch
        {
            JsonValueKind.Number => value.GetInt32(),
            JsonValueKind.String when int.TryParse(value.GetString(), out var parsed) => parsed,
            _ => throw new InvalidOperationException($"Master inspection field is invalid: {name}"),
        };
    }

    private static string RequiredString(JsonElement root, string name)
    {
        var value = root.GetProperty(name).GetString();
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException($"Master inspection field is empty: {name}")
            : value;
    }

    private static void EnsureSuccess(ProcessResult result, string operation)
    {
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"{operation} failed (exit {result.ExitCode}): {result.StandardError.Trim()}");
        }
    }

    private static string FindExistingParent(string parent)
    {
        var candidate = parent;
        while (!Directory.Exists(candidate))
        {
            candidate = Path.GetDirectoryName(candidate)
                ?? throw new InvalidOperationException("Master target has no existing ancestor.");
        }
        return candidate;
    }

    private static void RemoveNewEmptyParents(string parent, string existingParent)
    {
        var candidate = parent;
        while (!Path.GetFullPath(candidate).Equals(
                   Path.GetFullPath(existingParent),
                   StringComparison.OrdinalIgnoreCase)
               && Directory.Exists(candidate)
               && !Directory.EnumerateFileSystemEntries(candidate).Any())
        {
            Directory.Delete(candidate);
            candidate = Path.GetDirectoryName(candidate)
                ?? throw new InvalidOperationException("Master target parent chain is invalid.");
        }
    }
}
