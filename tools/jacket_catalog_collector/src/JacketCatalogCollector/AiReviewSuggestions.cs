using System.Globalization;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace JacketCatalogCollector;

internal sealed record AiReviewChoice(string OptionId, double Probability);

internal sealed record AiReviewSuggestion(
    string ObservationId, string ReferenceId, int Revision, string Status, string? Reason,
    List<AiReviewChoice> Choice, double? Margin, double? Noul)
{
    internal const string None = "NONE_OF_THE_ABOVE";
    internal bool PassesGate => Choice.Count == 2 && Choice[0].OptionId != None
        && Choice[0].Probability >= 0.95 && Margin >= 0.80 && Noul >= 0.80;
}

internal sealed record AiReviewDocument(
    int SchemaVersion, string Model, string MasterVersion, string MasterSourceHash,
    string CatalogIdentity, string CatalogCreatedAt, List<AiReviewSuggestion> Rows);

public sealed class AiReviewSuggestions(string artifactRoot, string repositoryRoot, IProcessRunner runner)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
    };

    internal static bool HasApiKey(string? key) => !string.IsNullOrWhiteSpace(key);

    internal static AiReviewDocument Parse(string json, ReviewProjection projection)
    {
        var document = JsonSerializer.Deserialize<AiReviewDocument>(json, JsonOptions)
            ?? throw new JsonException("補助 JSON が空です。");
        if (document.SchemaVersion != 1)
        {
            throw new JsonException("補助 JSON の版に対応していません。");
        }
        if (document.MasterVersion != projection.Master.MasterVersion
            || document.MasterSourceHash != projection.Master.SourceHash
            || document.CatalogIdentity != projection.Catalog.CatalogIdentity
            || document.CatalogCreatedAt != projection.Catalog.CreatedAt)
        {
            throw new JsonException("補助 JSON の入力世代が一致しません。");
        }
        if (string.IsNullOrWhiteSpace(document.Model))
        {
            throw new JsonException("補助 JSON のモデル名が不正です。");
        }
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in document.Rows)
        {
            if (row is null || string.IsNullOrWhiteSpace(row.ObservationId)
                || string.IsNullOrWhiteSpace(row.ReferenceId) || row.Revision < 0
                || !ids.Add(row.ObservationId) || !ValidResult(row))
            {
                throw new JsonException("補助 JSON の評価行が不正です。");
            }
        }
        return document;
    }

    private static bool ValidResult(AiReviewSuggestion row)
    {
        var validReason = (row.Status, row.Reason) switch
        {
            ("gate_passed", null) => true,
            ("hold", "threshold_not_met" or "none_of_the_above") => true,
            ("unavailable", "input_unverified" or "no_candidates") => true,
            ("error", "api_error" or "invalid_response") => true,
            _ => false,
        };
        if (!validReason || row.Choice.Count is not (0 or 2)
            || (row.Margin is { } margin && !Probability(margin))
            || (row.Noul is { } noul && !Probability(noul)))
        {
            return false;
        }
        if (row.Choice.Count == 0)
        {
            return row.Status is "unavailable" or "error" && row.Margin is null && row.Noul is null;
        }
        var first = row.Choice[0];
        var second = row.Choice[1];
        if (first is null || second is null
            || string.IsNullOrWhiteSpace(first.OptionId) || string.IsNullOrWhiteSpace(second.OptionId)
            || first.OptionId == second.OptionId
            || !Probability(first.Probability) || !Probability(second.Probability)
            || first.Probability < second.Probability
            || (first.Probability == second.Probability
                && string.CompareOrdinal(first.OptionId, second.OptionId) > 0)
            || row.Margin != first.Probability - second.Probability)
        {
            return false;
        }
        return (row.Status, row.Reason) switch
        {
            ("gate_passed", null) => row.PassesGate,
            ("hold", "threshold_not_met") => row.Noul is not null && !row.PassesGate
                && first.OptionId != AiReviewSuggestion.None,
            ("hold", "none_of_the_above") => row.Noul is null && first.OptionId == AiReviewSuggestion.None,
            ("error", _) => row.Noul is null,
            _ => false,
        };
    }

    private static bool Probability(double value) => double.IsFinite(value) && value is >= 0 and <= 1;

    internal static IEnumerable<string> CandidateIds(
        ReviewReference reference, IReadOnlyDictionary<string, ProjectionSong> songs)
    {
        var candidates = reference.CandidateEvaluation.Candidates
            .Select(item => item.SongId).Order(StringComparer.Ordinal)
            .Concat(reference.Candidates.Select(item => item.SongId).Order(StringComparer.Ordinal))
            .Where(id => id != AiReviewSuggestion.None && songs.ContainsKey(id))
            .Distinct(StringComparer.Ordinal)
            .Take(100)
            .ToArray();
        if (candidates.Length > 0)
        {
            return candidates;
        }

        // Python also treats U+001C through U+001F as whitespace when stripping song IDs.
        return songs.Where(item => item.Value.CoverageStatus == "uncollected"
                && item.Key != AiReviewSuggestion.None
                && !item.Key.All(character => char.IsWhiteSpace(character)
                    || character is >= '\u001c' and <= '\u001f'))
            .Select(item => item.Key)
            .Order(StringComparer.Ordinal)
            .Take(100);
    }

    internal AiReviewDocument? Load(ReviewProjection projection)
    {
        try
        {
            return Parse(File.ReadAllText(Path.Combine(artifactRoot, "ai-review-suggestions.v1.json")), projection);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    internal async Task<AiReviewDocument> EvaluateAsync(
        ReviewProjection projection, CollectorDatabasePaths paths, CancellationToken token)
    {
        var result = await runner.RunAsync(new ProcessRequest(
            "python",
            [
                "-X", "utf8", "-m", "tools.jacket_catalog_collector.ai_review_suggestions",
                "--catalog", paths.CatalogPath, "--master-db", paths.MasterPath,
                "--artifact-root", artifactRoot,
                "--master-version", projection.Master.MasterVersion,
                "--master-source-hash", projection.Master.SourceHash,
                "--catalog-identity", projection.Catalog.CatalogIdentity,
                "--catalog-created-at", projection.Catalog.CreatedAt,
            ],
            repositoryRoot), token);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"AI 評価プロセスが失敗しました (exit {result.ExitCode}).");
        }
        return Parse(result.StandardOutput, projection);
    }
}

public sealed record AiReviewCandidate(ProjectionSong Song, double? Probability)
{
    public string Label => Probability is { } probability
        ? $"{Song.Title} / {Song.Artist} ({probability.ToString("P1", CultureInfo.CurrentCulture)})"
        : $"{Song.Title} / {Song.Artist}";
}

public sealed class AiReviewGateRow(
    ManualReviewDraftRow draft, ProjectionSong candidate, IReadOnlyList<ProjectionSong> songs,
    double choice, double margin, double noul, Action selectionChanged) : INotifyPropertyChanged
{
    private bool isSelected;
    private ProjectionSong song = candidate;
    private bool isEditing;
    public event PropertyChangedEventHandler? PropertyChanged;
    public ManualReviewDraftRow Draft { get; } = draft;
    public IReadOnlyList<ProjectionSong> Songs { get; } = songs;
    public ProjectionSong Song
    {
        get => song;
        set
        {
            if (value is null || ReferenceEquals(song, value))
            {
                return;
            }
            song = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Song)));
            IsEditing = false;
        }
    }
    public bool IsEditing
    {
        get => isEditing;
        set
        {
            if (isEditing != value)
            {
                isEditing = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEditing)));
            }
        }
    }
    public bool IsSelected
    {
        get => isSelected;
        set
        {
            isSelected = value;
            selectionChanged();
        }
    }
    public string Scores => $"{choice:0.00} / {margin:0.00} / {noul:0.00}";
}
