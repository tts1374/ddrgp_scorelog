using System.Text.Json.Serialization;

namespace JacketCatalogCollector;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ReviewProjection
{
    [JsonPropertyName("projection_schema_version")]
    public required int ProjectionSchemaVersion { get; init; }

    [JsonPropertyName("master")]
    public required ProjectionMaster Master { get; init; }

    [JsonPropertyName("catalog")]
    public required ProjectionCatalog Catalog { get; init; }

    [JsonPropertyName("coverage")]
    public required ProjectionCoverage Coverage { get; init; }

    [JsonPropertyName("songs")]
    public required List<ProjectionSong> Songs { get; init; }

    [JsonPropertyName("review_references")]
    public required List<ReviewReference> ReviewReferences { get; init; }

    [JsonPropertyName("result_text_features")]
    public required ResultTextCoverage ResultTextFeatures { get; init; }

    [JsonPropertyName("near_jacket_inventory")]
    public required NearJacketInventory NearJackets { get; init; }

    [JsonPropertyName("release_readiness")]
    public required ReleaseReadiness ReleaseReadiness { get; init; }
}

public sealed record ResultTextCoverage
{
    [JsonPropertyName("songs")]
    public required List<ResultTextCoverageSong> Songs { get; init; }
}

public sealed record ResultTextCoverageSong(
    [property: JsonPropertyName("song_id"), JsonRequired] string SongId,
    [property: JsonPropertyName("title_count"), JsonRequired] int TitleCount,
    [property: JsonPropertyName("artist_count"), JsonRequired] int ArtistCount,
    [property: JsonPropertyName("status"), JsonRequired] string Status)
{
    public static string StatusFor(int title, int artist) => (title > 0, artist > 0) switch
    {
        (true, true) => "complete",
        (true, false) => "missing artist",
        (false, true) => "missing title",
        _ => "missing title/artist",
    };
}

public sealed record NearJacketInventory(
    [property: JsonPropertyName("status"), JsonRequired] string Status,
    [property: JsonPropertyName("reason"), JsonRequired] string? Reason,
    [property: JsonPropertyName("threshold"), JsonRequired] decimal Threshold,
    [property: JsonPropertyName("pair_count"), JsonRequired] int? PairCount,
    [property: JsonPropertyName("song_count"), JsonRequired] int? SongCount,
    [property: JsonPropertyName("incomplete_song_count"), JsonRequired] int? IncompleteSongCount,
    [property: JsonPropertyName("pairs"), JsonRequired] List<NearJacketPair> Pairs);

public sealed record NearJacketPair(
    [property: JsonPropertyName("rank"), JsonRequired] int Rank,
    [property: JsonPropertyName("song_id_a"), JsonRequired] string SongIdA,
    [property: JsonPropertyName("song_id_b"), JsonRequired] string SongIdB,
    [property: JsonPropertyName("reference_id_a"), JsonRequired] string ReferenceIdA,
    [property: JsonPropertyName("reference_id_b"), JsonRequired] string ReferenceIdB,
    [property: JsonPropertyName("distance"), JsonRequired] decimal Distance,
    [property: JsonPropertyName("risk_band"), JsonRequired] string RiskBand,
    [property: JsonPropertyName("common_chart_signatures"), JsonRequired] List<NearJacketChart> Charts,
    [property: JsonPropertyName("feature_status_a"), JsonRequired] string FeatureStatusA,
    [property: JsonPropertyName("feature_status_b"), JsonRequired] string FeatureStatusB,
    [property: JsonPropertyName("collection_required"), JsonRequired] bool CollectionRequired);

public sealed record NearJacketChart(
    [property: JsonPropertyName("play_style"), JsonRequired] string PlayStyle,
    [property: JsonPropertyName("difficulty"), JsonRequired] string Difficulty,
    [property: JsonPropertyName("level"), JsonRequired] int Level);

public sealed record ReleaseReadiness(
    [property: JsonPropertyName("uncollected"), JsonRequired] ReleaseReadinessCount Uncollected,
    [property: JsonPropertyName("unreviewed"), JsonRequired] ReleaseReadinessCount Unreviewed,
    [property: JsonPropertyName("near_m7_missing"), JsonRequired] ReleaseReadinessCount NearM7Missing,
    [property: JsonPropertyName("bind_release_pair"), JsonRequired] ReleaseBindStatus BindReleasePair,
    [property: JsonPropertyName("status"), JsonRequired] string Status);

public sealed record ReleaseReadinessCount(
    [property: JsonPropertyName("count"), JsonRequired] int? Count,
    [property: JsonPropertyName("status"), JsonRequired] string Status);

public sealed record ReleaseBindStatus(
    [property: JsonPropertyName("status"), JsonRequired] string Status);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ProjectionMaster
{
    [JsonPropertyName("path")]
    public required string Path { get; init; }
    [JsonPropertyName("master_version")]
    public required string MasterVersion { get; init; }
    [JsonPropertyName("source_hash")]
    public required string SourceHash { get; init; }
    [JsonPropertyName("song_count")]
    public required int SongCount { get; init; }
    [JsonPropertyName("chart_count")]
    public required int ChartCount { get; init; }
    [JsonPropertyName("grand_prix_song_count")]
    public required int GrandPrixSongCount { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ProjectionCatalog
{
    [JsonPropertyName("path")]
    public required string Path { get; init; }
    [JsonPropertyName("catalog_identity")]
    public required string CatalogIdentity { get; init; }
    [JsonPropertyName("schema_version")]
    public required int SchemaVersion { get; init; }
    [JsonPropertyName("created_at")]
    public required string CreatedAt { get; init; }
    [JsonPropertyName("current_feature_extractor_version")]
    public required string CurrentFeatureExtractorVersion { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ProjectionCoverage
{
    [JsonPropertyName("grand_prix_song_count")]
    public required int GrandPrixSongCount { get; init; }
    [JsonPropertyName("status_counts")]
    public required Dictionary<string, int> StatusCounts { get; init; }
    [JsonPropertyName("orphaned_reference_count")]
    public required int OrphanedReferenceCount { get; init; }
    [JsonPropertyName("orphan_reason_counts")]
    public required Dictionary<string, int> OrphanReasonCounts { get; init; }
    [JsonPropertyName("unassigned_unresolved_observation_count")]
    public required int UnassignedUnresolvedObservationCount { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ProjectionSong
{
    [JsonPropertyName("song_id")]
    public required string SongId { get; init; }
    [JsonPropertyName("title")]
    public required string Title { get; init; }
    [JsonPropertyName("artist")]
    public required string Artist { get; init; }
    [JsonPropertyName("master_version")]
    public required string MasterVersion { get; init; }
    [JsonPropertyName("coverage_status")]
    public required string CoverageStatus { get; init; }
    [JsonPropertyName("reference_count")]
    public required string ReferenceCount { get; init; }
    [JsonPropertyName("reason")]
    public required string Reason { get; init; }
    [JsonPropertyName("aliases")]
    public required List<string> Aliases { get; init; }

    [JsonIgnore]
    public string CoverageStatusDisplay => CollectionDisplayLabels.Status(CoverageStatus);

    [JsonIgnore]
    public string ReasonDisplay => CollectionDisplayLabels.Reason(Reason);

    [JsonIgnore]
    public string ResultTextStatus { get; internal set; } = "—";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ReviewReference
{
    [JsonPropertyName("source_image_path")]
    public required string? SourceImagePath { get; init; }
    [JsonPropertyName("reference_id")]
    public required string ReferenceId { get; init; }
    [JsonPropertyName("review_status")]
    public required string ReviewStatus { get; init; }
    [JsonPropertyName("current_status")]
    public required string CurrentStatus { get; init; }
    [JsonPropertyName("current_song_id")]
    public string? CurrentSongId { get; init; }
    [JsonPropertyName("reason")]
    public required string Reason { get; init; }
    [JsonPropertyName("observed_title")]
    public required string ObservedTitle { get; init; }
    [JsonPropertyName("observed_artist")]
    public required string ObservedArtist { get; init; }
    [JsonPropertyName("observation_status")]
    public required string ObservationStatus { get; init; }
    [JsonPropertyName("master_drift")]
    public required bool MasterDrift { get; init; }
    [JsonPropertyName("feature_extractor_version")]
    public required string FeatureExtractorVersion { get; init; }
    [JsonPropertyName("assigned_song")]
    public AssignedSong? AssignedSong { get; init; }
    [JsonPropertyName("candidates")]
    public required List<ReviewCandidate> Candidates { get; init; }
    [JsonPropertyName("stored_status")]
    public required string StoredStatus { get; init; }
    [JsonPropertyName("revision")]
    public required int Revision { get; init; }
    [JsonPropertyName("manual_action_id")]
    public required string? ManualActionId { get; init; }
    [JsonPropertyName("manual_note")]
    public required string ManualNote { get; init; }
    [JsonPropertyName("notes")]
    public required string Notes { get; init; }
    [JsonPropertyName("registered_route")]
    public required string RegisteredRoute { get; init; }
    [JsonPropertyName("processed_at")]
    public required string ProcessedAt { get; init; }
    [JsonPropertyName("history")]
    public required List<ReviewHistory> History { get; init; }
    [JsonPropertyName("candidate_evaluation")]
    public required CandidateEvaluation CandidateEvaluation { get; init; }

    [JsonIgnore]
    public string ReviewStatusDisplay => CollectionDisplayLabels.Status(ReviewStatus);

    [JsonIgnore]
    public string RegisteredAtDisplay => MainViewModel.FormatLocalTimestamp(ProcessedAt, "yyyy/MM/dd HH:mm");

    [JsonIgnore]
    public string CandidateDisplay => string.Join(
        "; ",
        Candidates.Select(candidate => $"{candidate.Title ?? candidate.SongId} ({candidate.Reason})"));

    [JsonIgnore]
    public string HistoryDisplay => string.Join(
        "; ",
        History.Select(item => $"r{item.AfterRevision} {item.Action} ({item.Note})"));

    [JsonIgnore]
    public string CandidateEvaluationDisplay => string.Join(
        "; ",
        CandidateEvaluation.Candidates.Select(candidate =>
            $"{candidate.Title} / {candidate.Artist} ({candidate.SongId})"));
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class CandidateEvaluation
{
    [JsonPropertyName("evaluation_schema_version")]
    public required string EvaluationSchemaVersion { get; init; }
    [JsonPropertyName("method_version")]
    public required string MethodVersion { get; init; }
    [JsonPropertyName("observation_id")]
    public required string ObservationId { get; init; }
    [JsonPropertyName("classification")]
    public required string Classification { get; init; }
    [JsonPropertyName("reason")]
    public required string Reason { get; init; }
    [JsonPropertyName("jacket_preview_path")]
    public string? JacketPreviewPath { get; init; }
    [JsonPropertyName("title")]
    public required CandidateEvaluationField Title { get; init; }
    [JsonPropertyName("artist")]
    public required CandidateEvaluationField Artist { get; init; }
    [JsonPropertyName("candidates")]
    public required List<CandidateEvaluationSong> Candidates { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class CandidateEvaluationField
{
    [JsonPropertyName("raw")]
    public required string Raw { get; init; }
    [JsonPropertyName("normalized")]
    public required string Normalized { get; init; }
    [JsonPropertyName("confidence")]
    public double? Confidence { get; init; }
    [JsonPropertyName("status")]
    public required string Status { get; init; }
    [JsonPropertyName("failure_reason")]
    public required string FailureReason { get; init; }

    [JsonIgnore]
    public string Display => Confidence is null
        ? $"{Raw} [{Status}]"
        : $"{Raw} [{Confidence:P1}, {Status}]";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class CandidateEvaluationSong
{
    [JsonPropertyName("song_id")]
    public required string SongId { get; init; }
    [JsonPropertyName("title")]
    public required string Title { get; init; }
    [JsonPropertyName("artist")]
    public required string Artist { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ReviewHistory
{
    [JsonPropertyName("action_id")]
    public required string ActionId { get; init; }
    [JsonPropertyName("action")]
    public required string Action { get; init; }
    [JsonPropertyName("before_status")]
    public required string BeforeStatus { get; init; }
    [JsonPropertyName("after_status")]
    public required string AfterStatus { get; init; }
    [JsonPropertyName("before_song_id")]
    public string? BeforeSongId { get; init; }
    [JsonPropertyName("after_song_id")]
    public string? AfterSongId { get; init; }
    [JsonPropertyName("reason")]
    public required string Reason { get; init; }
    [JsonPropertyName("note")]
    public required string Note { get; init; }
    [JsonPropertyName("action_at")]
    public required string ActionAt { get; init; }
    [JsonPropertyName("before_revision")]
    public required int BeforeRevision { get; init; }
    [JsonPropertyName("after_revision")]
    public required int AfterRevision { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class AssignedSong
{
    [JsonPropertyName("song_id")]
    public required string SongId { get; init; }
    [JsonPropertyName("title")]
    public string? Title { get; init; }
    [JsonPropertyName("artist")]
    public string? Artist { get; init; }
    [JsonPropertyName("master_song_missing")]
    public required bool MasterSongMissing { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ReviewCandidate
{
    [JsonPropertyName("song_id")]
    public required string SongId { get; init; }
    [JsonPropertyName("title")]
    public string? Title { get; init; }
    [JsonPropertyName("artist")]
    public string? Artist { get; init; }
    [JsonPropertyName("reason")]
    public required string Reason { get; init; }
    [JsonPropertyName("master_song_missing")]
    public required bool MasterSongMissing { get; init; }
}
