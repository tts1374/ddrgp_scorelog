using System.ComponentModel;
using System.Text.Json.Serialization;

namespace JacketCatalogCollector;

public sealed record RegistryPresentation(
    [property: JsonRequired] string Title, [property: JsonRequired] string Artist);
public sealed record RegistrySong(
    [property: JsonRequired] string SongId,
    [property: JsonRequired] RegistryPresentation[] Presentations)
{
    public string Display => $"{Presentations[0].Title} / {Presentations[0].Artist} ({SongId})";
    public bool MatchesSearch(string query) =>
        SongId.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
        Display.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
        Presentations.Any(p =>
            p.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            p.Artist.Contains(query, StringComparison.CurrentCultureIgnoreCase));
}
public sealed record SimilarRegistrySong(
    [property: JsonRequired] string SongId,
    [property: JsonRequired] RegistryPresentation[] Presentations,
    [property: JsonRequired] string Reason);
public sealed record UnregisteredSong(
    [property: JsonRequired] string Title,
    [property: JsonRequired] string Artist,
    [property: JsonRequired] string CandidateSongId,
    [property: JsonRequired] string Version,
    [property: JsonRequired] string SourceVersion,
    [property: JsonRequired] string Bpm,
    [property: JsonRequired] string Availability,
    [property: JsonRequired] string[] OfficialSlots,
    [property: JsonRequired] bool OfficialExactMatch,
    [property: JsonRequired] bool GrandPrixPlayAvailable,
    [property: JsonRequired] SimilarRegistrySong[] SimilarExistingSongs,
    [property: JsonRequired] string? RecommendedMode,
    [property: JsonRequired] string RecommendationHint);
public sealed record UnregisteredSongReport(
    [property: JsonRequired] int SchemaVersion,
    [property: JsonRequired] UnregisteredSong[] Songs,
    [property: JsonRequired] RegistrySong[] ExistingSongs);
public sealed record RegistryDecision(
    string Title, string Artist, string CandidateSongId, string Mode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TargetSongId);

public sealed class UnregisteredSongReviewRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public UnregisteredSong Song { get; }
    private readonly RegistrySong[] allAliasTargets;
    private string aliasSearch = "";
    public RegistrySong[] AliasTargets => string.IsNullOrWhiteSpace(aliasSearch) ? allAliasTargets :
        allAliasTargets.Where(s => s.MatchesSearch(aliasSearch)).ToArray();
    public string AliasSearch
    {
        get => aliasSearch;
        set
        {
            aliasSearch = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AliasSearch)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AliasTargets)));
        }
    }
    public string[] RegistrationModes { get; } =
        ["未選択（登録方法を選んでください）", "新曲として登録", "既存曲の別表記（alias）として紐付け"];
    private int selectedMode;
    private RegistrySong? selectedTarget;

    public UnregisteredSongReviewRow(UnregisteredSong song, RegistrySong[] existing)
    {
        Song = song;
        selectedMode = song.RecommendedMode == "new" ? 1 : 0;
        var similar = song.SimilarExistingSongs.Select(s => s.SongId).ToHashSet();
        allAliasTargets = existing.OrderByDescending(s => similar.Contains(s.SongId))
            .ThenBy(s => s.Display, StringComparer.CurrentCulture).ToArray();
    }
    public int SelectedMode
    {
        get => selectedMode;
        set { selectedMode = value; Notify(); }
    }
    public RegistrySong? SelectedTarget
    {
        get => selectedTarget;
        set { selectedTarget = value; Notify(); }
    }
    public bool IsAlias => SelectedMode == 2;
    public bool IsComplete => SelectedMode == 1 || IsAlias && SelectedTarget is not null;
    public bool NeedsAttention => !IsComplete;
    public bool HasSimilarSongs => Song.SimilarExistingSongs.Length > 0;
    public string Metadata => $"{Song.CandidateSongId} · {Song.Version} / {Song.SourceVersion} · BPM {Song.Bpm}";
    public string OfficialDisplay => $"公式: {string.Join(" / ", Song.OfficialSlots)}";
    public string SimilarDisplay => Song.SimilarExistingSongs.Length == 0 ? "類似曲なし" : $"類似曲あり ({Song.SimilarExistingSongs.Length} 件)";
    public string SimilarDetails => string.Join("\n", Song.SimilarExistingSongs.Select(s =>
        $"{s.Presentations[0].Title} / {s.Presentations[0].Artist} ({s.SongId}): {s.Reason}"));
    public RegistryDecision Decision => new(Song.Title, Song.Artist, Song.CandidateSongId,
        IsAlias ? "alias" : "new", IsAlias ? SelectedTarget?.SongId : null);
    private void Notify()
    {
        foreach (var name in new[] { nameof(SelectedMode), nameof(SelectedTarget), nameof(IsAlias), nameof(IsComplete), nameof(NeedsAttention) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
