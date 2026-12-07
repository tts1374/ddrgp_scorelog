using System.Text.Json;
using System.Text.Json.Serialization;
using System.IO;

namespace JacketCatalogCollector;

public sealed class ProjectionJsonLoader
{
    private static readonly HashSet<string> ReviewStatuses =
        ["auto_confirmed", "manual_confirmed", "needs_review", "unresolved", "rejected", "orphaned"];
    private static readonly HashSet<string> StoredStatuses =
        ["auto_confirmed", "manual_confirmed", "needs_review", "unresolved", "rejected"];
    private static readonly HashSet<string> ReviewActions =
        ["manual_confirm", "reassign", "reject", "reopen"];
    private static readonly HashSet<string> CandidateClassifications =
        ["exact_unique", "alias_unique", "ambiguous", "no_candidate", "low_confidence",
            "evaluation_failed", "evaluation_unavailable", "not_eligible"];
    private static readonly HashSet<string> CandidateFieldStatuses =
        ["ok", "empty", "low_confidence", "engine_unavailable", "ocr_failed", "not_evaluated"];
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = false,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
    };

    public ReviewProjection Load(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidOperationException("Projection stdout is empty.");
        }
        ReviewProjection projection;
        try
        {
            projection = JsonSerializer.Deserialize<ReviewProjection>(json, Options)
                ?? throw new InvalidOperationException("Projection JSON is null.");
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException("Projection JSON is invalid.", exception);
        }
        Validate(projection);
        return projection;
    }

    private static void Validate(ReviewProjection projection)
    {
        if (projection.ProjectionSchemaVersion != 7)
        {
            throw new InvalidOperationException(
                $"Unsupported projection schema version: {projection.ProjectionSchemaVersion}");
        }
        RequireValue(projection.Master, "master");
        RequireValue(projection.Catalog, "catalog");
        RequireValue(projection.Coverage, "coverage");
        RequireValue(projection.Songs, "songs");
        RequireValue(projection.ReviewReferences, "review_references");
        RequireValue(projection.Coverage.StatusCounts, "coverage.status_counts");
        RequireValue(projection.Coverage.OrphanReasonCounts, "coverage.orphan_reason_counts");
        RequireText(projection.Master.Path, "master.path");
        RequireText(projection.Master.MasterVersion, "master.master_version");
        RequireText(projection.Master.SourceHash, "master.source_hash");
        if (projection.Master.SongCount <= 0
            || projection.Master.ChartCount <= 0
            || projection.Master.GrandPrixSongCount < 0)
        {
            throw new InvalidOperationException("Projection master counts are invalid.");
        }
        RequireText(projection.Catalog.Path, "catalog.path");
        RequireText(projection.Catalog.CatalogIdentity, "catalog.catalog_identity");
        RequireString(projection.Catalog.CreatedAt, "catalog.created_at");
        RequireText(
            projection.Catalog.CurrentFeatureExtractorVersion,
            "catalog.current_feature_extractor_version");
        if (projection.Catalog.CatalogIdentity != "ddrgp-local-jacket-reference-catalog"
            || projection.Catalog.SchemaVersion != 1)
        {
            throw new InvalidOperationException("Projection catalog identity or schema is unsupported.");
        }
        if (projection.Master.GrandPrixSongCount != projection.Coverage.GrandPrixSongCount
            || projection.Songs.Count != projection.Coverage.GrandPrixSongCount)
        {
            throw new InvalidOperationException("Projection GP coverage denominator is inconsistent.");
        }
        if (projection.Coverage.StatusCounts.Keys.Any(string.IsNullOrWhiteSpace)
            || projection.Coverage.StatusCounts.Values.Any(count => count < 0)
            || projection.Coverage.StatusCounts.Values.Sum() != projection.Coverage.GrandPrixSongCount)
        {
            throw new InvalidOperationException("Projection coverage status counts are invalid.");
        }
        foreach (var song in projection.Songs)
        {
            RequireValue(song, "songs row");
            RequireText(song.SongId, "songs.song_id");
            RequireText(song.Title, "songs.title");
            RequireString(song.Artist, "songs.artist");
            RequireString(song.MasterVersion, "songs.master_version");
            RequireString(song.Reason, "songs.reason");
            RequireValue(song.Aliases, "songs.aliases");
            foreach (var alias in song.Aliases)
            {
                RequireString(alias, "songs.aliases row");
            }
            if (!int.TryParse(song.ReferenceCount, out var referenceCount)
                || referenceCount < 0)
            {
                throw new InvalidOperationException("Projection song row is invalid.");
            }
        }
        var songStatusCounts = projection.Songs
            .GroupBy(song => song.CoverageStatus, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        if (songStatusCounts.Count != projection.Coverage.StatusCounts.Count
            || songStatusCounts.Any(
                item => item.Value != projection.Coverage.StatusCounts.GetValueOrDefault(item.Key)))
        {
            throw new InvalidOperationException(
                "Projection coverage counts do not match the song status histogram.");
        }
        foreach (var review in projection.ReviewReferences)
        {
            RequireValue(review, "review_references row");
            RequireText(review.ReferenceId, "review_references.reference_id");
            RequireString(review.Reason, "review_references.reason");
            RequireString(review.CurrentStatus, "review_references.current_status");
            RequireString(review.ObservedTitle, "review_references.observed_title");
            RequireString(review.ObservedArtist, "review_references.observed_artist");
            RequireString(review.ObservationStatus, "review_references.observation_status");
            RequireText(review.FeatureExtractorVersion, "review_references.feature_extractor_version");
            RequireString(review.Notes, "review_references.notes");
            RequireString(review.RegisteredRoute, "review_references.registered_route");
            RequireText(review.ProcessedAt, "review_references.processed_at");
            if (review.SourceImagePath is not null
                && (string.IsNullOrWhiteSpace(review.SourceImagePath)
                    || !Path.IsPathFullyQualified(review.SourceImagePath)))
            {
                throw new InvalidOperationException(
                    "Projection source_image_path must be null or an absolute path.");
            }
            RequireValue(review.Candidates, "review_references.candidates");
            if (!ReviewStatuses.Contains(review.ReviewStatus))
            {
                throw new InvalidOperationException("Projection review status is invalid.");
            }
            if (!StoredStatuses.Contains(review.CurrentStatus)
                || review.CurrentStatus != review.StoredStatus
                || review.Notes != review.ManualNote)
            {
                throw new InvalidOperationException("Projection current review state is invalid.");
            }
            if (review.AssignedSong is not null)
            {
                RequireText(review.AssignedSong.SongId, "review_references.assigned_song.song_id");
            }
            if (review.CurrentSongId != review.AssignedSong?.SongId)
            {
                throw new InvalidOperationException("Projection current song state is invalid.");
            }
            foreach (var candidate in review.Candidates)
            {
                RequireValue(candidate, "review_references.candidates row");
                RequireText(candidate.SongId, "review_references.candidates.song_id");
                RequireString(candidate.Reason, "review_references.candidates.reason");
            }
            RequireString(review.StoredStatus, "review_references.stored_status");
            RequireString(review.ManualNote, "review_references.manual_note");
            RequireValue(review.History, "review_references.history");
            RequireValue(review.CandidateEvaluation, "review_references.candidate_evaluation");
            var evaluation = review.CandidateEvaluation;
            RequireText(evaluation.EvaluationSchemaVersion, "candidate_evaluation.evaluation_schema_version");
            RequireText(evaluation.MethodVersion, "candidate_evaluation.method_version");
            RequireString(evaluation.ObservationId, "candidate_evaluation.observation_id");
            RequireText(evaluation.Reason, "candidate_evaluation.reason");
            RequireValue(evaluation.Title, "candidate_evaluation.title");
            RequireValue(evaluation.Artist, "candidate_evaluation.artist");
            RequireValue(evaluation.Candidates, "candidate_evaluation.candidates");
            if (evaluation.EvaluationSchemaVersion != "m5c-unresolved-candidate-evaluation-v1"
                || !CandidateClassifications.Contains(evaluation.Classification)
                || evaluation.Title.Confidence is < 0 or > 1
                || evaluation.Artist.Confidence is < 0 or > 1
                || !CandidateFieldStatuses.Contains(evaluation.Title.Status)
                || !CandidateFieldStatuses.Contains(evaluation.Artist.Status))
            {
                throw new InvalidOperationException("Projection candidate evaluation is invalid.");
            }
            foreach (var field in new[] { evaluation.Title, evaluation.Artist })
            {
                RequireString(field.Raw, "candidate_evaluation field raw");
                RequireString(field.Normalized, "candidate_evaluation field normalized");
                RequireString(field.FailureReason, "candidate_evaluation field failure_reason");
            }
            foreach (var candidate in evaluation.Candidates)
            {
                RequireText(candidate.SongId, "candidate_evaluation.candidates.song_id");
                RequireText(candidate.Title, "candidate_evaluation.candidates.title");
                RequireText(candidate.Artist, "candidate_evaluation.candidates.artist");
            }
            if ((evaluation.Classification is "exact_unique" or "alias_unique"
                    && evaluation.Candidates.Count != 1)
                || (evaluation.Classification == "ambiguous" && evaluation.Candidates.Count < 1)
                || (evaluation.Classification is "no_candidate" or "low_confidence"
                        or "evaluation_failed" or "evaluation_unavailable" or "not_eligible"
                    && evaluation.Candidates.Count != 0)
                || (evaluation.Classification == "not_eligible"
                    && review.StoredStatus == "unresolved")
                || (evaluation.Classification != "not_eligible"
                    && review.StoredStatus != "unresolved"))
            {
                throw new InvalidOperationException(
                    "Projection candidate evaluation classification is inconsistent.");
            }
            if (review.Revision < 0 || !StoredStatuses.Contains(review.StoredStatus))
            {
                throw new InvalidOperationException("Projection review revision or stored status is invalid.");
            }
            var expectedRevision = 0;
            string? previousStatus = null;
            string? previousSongId = null;
            foreach (var history in review.History)
            {
                RequireText(history.ActionId, "review_references.history.action_id");
                RequireString(history.Reason, "review_references.history.reason");
                RequireString(history.Note, "review_references.history.note");
                RequireText(history.ActionAt, "review_references.history.action_at");
                if (!ReviewActions.Contains(history.Action)
                    || !StoredStatuses.Contains(history.BeforeStatus)
                    || !StoredStatuses.Contains(history.AfterStatus)
                    || history.BeforeRevision != expectedRevision
                    || history.AfterRevision != history.BeforeRevision + 1)
                {
                    throw new InvalidOperationException("Projection review history is invalid.");
                }
                if (expectedRevision > 0
                    && (history.BeforeStatus != previousStatus
                        || history.BeforeSongId != previousSongId))
                {
                    throw new InvalidOperationException(
                        "Projection review history state is discontinuous.");
                }
                if ((history.Action is "manual_confirm" or "reassign"
                        && (history.AfterSongId is null
                            || history.AfterStatus != "manual_confirmed"))
                    || (history.Action == "reject"
                        && (history.AfterSongId != history.BeforeSongId
                            || history.AfterStatus != "rejected"))
                    || (history.Action == "reopen"
                        && (history.AfterSongId is not null
                            || history.AfterStatus != "needs_review")))
                {
                    throw new InvalidOperationException(
                        "Projection review history action semantics are invalid.");
                }
                if ((history.Action == "manual_confirm"
                        && history.BeforeStatus is not ("needs_review" or "unresolved" or "rejected"))
                    || (history.Action == "reassign"
                        && history.BeforeStatus is not ("auto_confirmed" or "manual_confirmed"))
                    || (history.Action == "reopen" && history.BeforeStatus != "rejected"))
                {
                    throw new InvalidOperationException(
                        "Projection review history action source is invalid.");
                }
                previousStatus = history.AfterStatus;
                previousSongId = history.AfterSongId;
                expectedRevision = history.AfterRevision;
            }
            if (expectedRevision != review.Revision)
            {
                throw new InvalidOperationException("Projection review history revision is inconsistent.");
            }
            if (review.History.Count > 0)
            {
                var last = review.History[^1];
                if (review.StoredStatus != last.AfterStatus
                    || review.AssignedSong?.SongId != last.AfterSongId
                    || review.ManualActionId != last.ActionId
                    || review.ManualNote != last.Note)
                {
                    throw new InvalidOperationException(
                        "Projection current review state does not match history.");
                }
            }
            else if (review.Revision != 0
                || review.StoredStatus is "manual_confirmed" or "rejected"
                || review.ManualActionId is not null
                || review.ManualNote != "")
            {
                throw new InvalidOperationException(
                    "Projection review row has manual state without history.");
            }
        }
        ValidateResultText(projection);
    }

    private static void ValidateResultText(ReviewProjection projection)
    {
        RequireValue(projection.ResultTextFeatures, "result_text_features");
        RequireValue(projection.ResultTextFeatures.Songs, "result_text_features.songs");
        RequireValue(projection.NearJackets, "near_jacket_inventory");
        RequireValue(projection.ReleaseReadiness, "release_readiness");
        var songs = new Dictionary<string, ProjectionSong>(StringComparer.Ordinal);
        foreach (var song in projection.Songs)
        {
            if (!songs.TryAdd(song.SongId, song))
                throw new InvalidOperationException("Projection has duplicate song IDs.");
        }
        var statusBySong = new Dictionary<string, string>(StringComparer.Ordinal);
        string? previousId = null;
        foreach (var feature in projection.ResultTextFeatures.Songs)
        {
            RequireValue(feature, "result_text_features.songs row");
            RequireText(feature.SongId, "result_text_features.songs.song_id");
            if (!songs.ContainsKey(feature.SongId)
                || (previousId is not null && CompareUnicode(previousId, feature.SongId) >= 0)
                || feature.TitleCount < 0 || feature.ArtistCount < 0
                || feature.Status != ResultTextCoverageSong.StatusFor(feature.TitleCount, feature.ArtistCount))
            {
                throw new InvalidOperationException("Projection result text song coverage is invalid.");
            }
            statusBySong.Add(feature.SongId, feature.Status);
            previousId = feature.SongId;
        }
        if (statusBySong.Count != songs.Count)
            throw new InvalidOperationException("Projection result text coverage must include every GP song.");

        var references = new Dictionary<string, ReviewReference>(StringComparer.Ordinal);
        foreach (var reference in projection.ReviewReferences)
        {
            if (!references.TryAdd(reference.ReferenceId, reference))
                throw new InvalidOperationException("Projection has duplicate reference IDs.");
        }
        ValidateInventory(projection.NearJackets, songs, references, statusBySong,
            projection.Catalog.CurrentFeatureExtractorVersion);

        var readiness = projection.ReleaseReadiness;
        var uncollected = projection.Songs.Count(song => song.CoverageStatus == "uncollected");
        var unreviewed = projection.ReviewReferences.Count(
            reference => reference.StoredStatus is "needs_review" or "unresolved");
        var missing = projection.NearJackets.IncompleteSongCount;
        if (!ReadinessMatches(readiness.Uncollected, uncollected)
            || !ReadinessMatches(readiness.Unreviewed, unreviewed)
            || !ReadinessMatches(readiness.NearM7Missing, missing)
            || readiness.BindReleasePair?.Status != "not_run"
            || readiness.Status != (uncollected == 0 && unreviewed == 0 && missing == 0
                ? "ready_to_validate" : "blocked"))
        {
            throw new InvalidOperationException("Projection release readiness is inconsistent.");
        }
    }

    private static bool ReadinessMatches(ReleaseReadinessCount? gate, int? expected) =>
        gate is not null && gate.Count == expected
        && gate.Status == (expected is null ? "unavailable" : expected == 0 ? "passed" : "blocked");

    private static void ValidateInventory(
        NearJacketInventory inventory,
        Dictionary<string, ProjectionSong> songs,
        Dictionary<string, ReviewReference> references,
        Dictionary<string, string> statusBySong,
        string extractorVersion)
    {
        RequireValue(inventory.Pairs, "near_jacket_inventory.pairs");
        if (inventory.Threshold != 0.12m)
            throw new InvalidOperationException("Projection near jacket threshold is invalid.");
        if (inventory.Status == "unavailable")
        {
            if (inventory.Reason is not ("unsupported_confirmed_extractor" or "invalid_confirmed_feature")
                || inventory.PairCount is not null || inventory.SongCount is not null
                || inventory.IncompleteSongCount is not null || inventory.Pairs.Count != 0)
            {
                throw new InvalidOperationException("Unavailable projection near jacket inventory is invalid.");
            }
            return;
        }
        if (inventory.Status != "available" || inventory.Reason is not null
            || inventory.PairCount != inventory.Pairs.Count)
        {
            throw new InvalidOperationException("Projection near jacket inventory is invalid.");
        }

        var pairIds = new HashSet<(string, string)>();
        var songIds = new HashSet<string>(StringComparer.Ordinal);
        var rank = 0;
        NearJacketPair? previous = null;
        foreach (var pair in inventory.Pairs)
        {
            RequireValue(pair, "near_jacket_inventory.pairs row");
            RequireText(pair.SongIdA, "near_jacket_inventory.pairs.song_id_a");
            RequireText(pair.SongIdB, "near_jacket_inventory.pairs.song_id_b");
            RequireText(pair.ReferenceIdA, "near_jacket_inventory.pairs.reference_id_a");
            RequireText(pair.ReferenceIdB, "near_jacket_inventory.pairs.reference_id_b");
            if (!statusBySong.TryGetValue(pair.SongIdA, out var statusA)
                || !statusBySong.TryGetValue(pair.SongIdB, out var statusB)
                || CompareUnicode(pair.SongIdA, pair.SongIdB) >= 0
                || !pairIds.Add((pair.SongIdA, pair.SongIdB))
                || pair.Rank != ++rank || !ValidRiskBand(pair)
                || !ValidNearReference(references.GetValueOrDefault(pair.ReferenceIdA), pair.SongIdA, extractorVersion)
                || !ValidNearReference(references.GetValueOrDefault(pair.ReferenceIdB), pair.SongIdB, extractorVersion)
                || pair.FeatureStatusA != statusA || pair.FeatureStatusB != statusB
                || pair.CollectionRequired != (statusA != "complete" || statusB != "complete")
                || (previous is not null && ComparePairs(previous, pair, songs) >= 0))
            {
                throw new InvalidOperationException("Projection near jacket pair is inconsistent.");
            }
            ValidateCharts(pair.Charts);
            songIds.Add(pair.SongIdA);
            songIds.Add(pair.SongIdB);
            previous = pair;
        }
        if (inventory.SongCount != songIds.Count
            || inventory.IncompleteSongCount != songIds.Count(id => statusBySong[id] != "complete"))
        {
            throw new InvalidOperationException("Projection near jacket song counts are inconsistent.");
        }
    }

    private static bool ValidNearReference(ReviewReference? reference, string songId, string extractorVersion) =>
        reference is not null && reference.StoredStatus is "auto_confirmed" or "manual_confirmed"
        && reference.CurrentSongId == songId && reference.FeatureExtractorVersion == extractorVersion;

    private static bool ValidRiskBand(NearJacketPair pair) =>
        decimal.Round(pair.Distance, 6) == pair.Distance && pair.RiskBand switch
        {
            // A raw distance on either side of a boundary can round to the same number.
            "A" => pair.Distance is >= 0 and <= 0.05m,
            "B" => pair.Distance is >= 0.05m and <= 0.10m,
            "C" => pair.Distance is >= 0.10m and <= 0.11m,
            "D" => pair.Distance is >= 0.11m and <= 0.12m,
            _ => false,
        };

    private static void ValidateCharts(List<NearJacketChart> charts)
    {
        RequireValue(charts, "common_chart_signatures");
        if (charts.Count == 0)
            throw new InvalidOperationException("Projection near jacket pair has no common chart.");
        NearJacketChart? previous = null;
        foreach (var chart in charts)
        {
            RequireValue(chart, "common_chart_signatures row");
            if (chart.PlayStyle?.ToUpperInvariant() is not ("SINGLE" or "DOUBLE")
                || chart.Difficulty?.ToUpperInvariant() is not ("BEGINNER" or "BASIC" or "DIFFICULT" or "EXPERT" or "CHALLENGE")
                || chart.Level is < 1 or > 19 || (previous is not null && CompareCharts(previous, chart) >= 0))
            {
                throw new InvalidOperationException("Projection common chart signatures are invalid.");
            }
            previous = chart;
        }
    }

    private static int CompareCharts(NearJacketChart left, NearJacketChart right) =>
        (CompareUnicode(left.PlayStyle, right.PlayStyle), CompareUnicode(left.Difficulty, right.Difficulty),
            left.Level.CompareTo(right.Level)).CompareTo((0, 0, 0));

    private static int ComparePairs(
        NearJacketPair left, NearJacketPair right, Dictionary<string, ProjectionSong> songs) =>
        (left.Distance.CompareTo(right.Distance),
            CompareUnicode(songs[left.SongIdA].Title, songs[right.SongIdA].Title),
            CompareUnicode(songs[left.SongIdB].Title, songs[right.SongIdB].Title),
            CompareUnicode(left.SongIdA, right.SongIdA),
            CompareUnicode(left.SongIdB, right.SongIdB)).CompareTo((0, 0, 0, 0, 0));

    private static int CompareUnicode(string left, string right)
    {
        var first = left.EnumerateRunes();
        var second = right.EnumerateRunes();
        while (first.MoveNext())
        {
            if (!second.MoveNext()) return 1;
            var order = first.Current.Value.CompareTo(second.Current.Value);
            if (order != 0) return order;
        }
        return second.MoveNext() ? -1 : 0;
    }

    private static void RequireText(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"Projection field is empty: {field}");
        }
    }

    private static void RequireString(string? value, string field)
    {
        if (value is null)
        {
            throw new InvalidOperationException($"Projection field is null: {field}");
        }
    }

    private static void RequireValue<T>(T? value, string field)
    {
        if (value is null)
        {
            throw new InvalidOperationException($"Projection field is null: {field}");
        }
    }
}

public interface IProjectionService
{
    Task<ReviewProjection> LoadAsync(
        string masterPath,
        string catalogPath,
        CancellationToken cancellationToken);
}

public sealed class ManualReviewXlsxImportResult
{
    [JsonPropertyName("metadata")]
    public required Dictionary<string, string> Metadata { get; init; }

    [JsonPropertyName("drafts")]
    public required List<ManualReviewDraft> Drafts { get; init; }
}

public interface IManualReviewXlsxImportService
{
    Task<ManualReviewXlsxImportResult> ImportManualReviewXlsxAsync(
        string masterPath,
        string catalogPath,
        string inputPath,
        CancellationToken cancellationToken);
}

public interface IManualReviewXlsxExportService
{
    Task ExportManualReviewXlsxAsync(
        string masterPath,
        string catalogPath,
        string outputPath,
        CancellationToken cancellationToken);
}

public sealed class ProjectionService(
    IProcessRunner processRunner,
    ProjectionJsonLoader loader,
    string repositoryRoot,
    string pythonExecutable = "python",
    string? artifactRoot = null) : IProjectionService,
    IManualReviewXlsxImportService,
    IManualReviewXlsxExportService
{
    private static readonly JsonSerializerOptions ImportOptions = new()
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public async Task<ReviewProjection> LoadAsync(
        string masterPath,
        string catalogPath,
        CancellationToken cancellationToken)
    {
        var arguments = new List<string>
        {
            "-X",
            "utf8",
            "-m",
            "tools.vision_poc.jacket_catalog_review_projection",
            "--catalog",
            Path.GetFullPath(catalogPath),
            "--master-db",
            Path.GetFullPath(masterPath),
        };
        if (artifactRoot is not null)
        {
            arguments.Add("--artifact-root");
            arguments.Add(Path.GetFullPath(artifactRoot));
        }
        var result = await processRunner.RunAsync(
            new ProcessRequest(
                pythonExecutable,
                arguments,
                repositoryRoot),
            cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Catalog projection failed (exit {result.ExitCode}): {result.StandardError.Trim()}");
        }
        return loader.Load(result.StandardOutput);
    }

    public async Task GenerateReportAsync(
        string masterPath,
        string catalogPath,
        string outputDirectory,
        CancellationToken cancellationToken)
    {
        if (artifactRoot is null)
        {
            throw new InvalidOperationException("Candidate artifact root is not configured.");
        }
        var result = await processRunner.RunAsync(
            new ProcessRequest(
                pythonExecutable,
                [
                    "-X", "utf8", "-m", "tools.vision_poc.jacket_catalog_review_projection",
                    "--catalog", Path.GetFullPath(catalogPath),
                    "--master-db", Path.GetFullPath(masterPath),
                    "--artifact-root", Path.GetFullPath(artifactRoot),
                    "--report-output-dir", Path.GetFullPath(outputDirectory),
                ],
                repositoryRoot),
            cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Candidate report failed (exit {result.ExitCode}): {result.StandardError.Trim()}");
        }
        loader.Load(result.StandardOutput);
    }

    public async Task ExportManualReviewXlsxAsync(
        string masterPath,
        string catalogPath,
        string outputPath,
        CancellationToken cancellationToken)
    {
        if (artifactRoot is null)
        {
            throw new InvalidOperationException("Manual review XLSX export requires candidate artifact root.");
        }
        var result = await processRunner.RunAsync(
            new ProcessRequest(
                pythonExecutable,
                [
                    "-X", "utf8", "-m", "tools.vision_poc.jacket_catalog_review_projection",
                    "--catalog", Path.GetFullPath(catalogPath),
                    "--master-db", Path.GetFullPath(masterPath),
                    "--artifact-root", Path.GetFullPath(artifactRoot),
                    "--manual-xlsx-output", Path.GetFullPath(outputPath),
                ],
                repositoryRoot),
            cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Manual review XLSX export failed (exit {result.ExitCode}): "
                + result.StandardError.Trim());
        }
        loader.Load(result.StandardOutput);
    }

    public async Task<ManualReviewXlsxImportResult> ImportManualReviewXlsxAsync(
        string masterPath,
        string catalogPath,
        string inputPath,
        CancellationToken cancellationToken)
    {
        if (artifactRoot is null)
        {
            throw new InvalidOperationException("Manual review XLSX import requires candidate artifact root.");
        }
        var result = await processRunner.RunAsync(
            new ProcessRequest(
                pythonExecutable,
                [
                    "-X", "utf8", "-m", "tools.vision_poc.jacket_catalog_review_projection",
                    "--catalog", Path.GetFullPath(catalogPath),
                    "--master-db", Path.GetFullPath(masterPath),
                    "--artifact-root", Path.GetFullPath(artifactRoot),
                    "--manual-xlsx-input", Path.GetFullPath(inputPath),
                ],
                repositoryRoot),
            cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Manual review XLSX import failed (exit {result.ExitCode}): "
                + result.StandardError.Trim());
        }
        try
        {
            return JsonSerializer.Deserialize<ManualReviewXlsxImportResult>(
                       result.StandardOutput,
                       ImportOptions)
                   ?? throw new InvalidOperationException(
                       "Manual review XLSX import result is null.");
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException(
                "Manual review XLSX import result is invalid.", exception);
        }
    }
}
