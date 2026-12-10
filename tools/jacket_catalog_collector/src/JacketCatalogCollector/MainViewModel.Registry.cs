using System.Collections.ObjectModel;
using System.ComponentModel;

namespace JacketCatalogCollector;

public sealed partial class MainViewModel
{
    public ObservableCollection<UnregisteredSongReviewRow> UnregisteredSongs { get; } = [];
    private int registeredSongCount;
    public bool HasUnregisteredSongs => UnregisteredSongs.Count > 0;
    public bool HasUnregisteredAttention => UnregisteredSongs.Any(s => !s.IsComplete);
    public bool CanRegisterUnregisteredSongs => HasUnregisteredSongs && CanUpdateMaster && UnregisteredSongs.All(s => s.IsComplete);
    public string UnregisteredTitle => $"未登録の曲を確認して登録（{UnregisteredSongs.Count} 曲）";
    public string UnregisteredSelectionDisplay => $"{UnregisteredSongs.Count(s => s.IsComplete)} / {UnregisteredSongs.Count} 曲 選択済み";
    public string RegisterUnregisteredButtonDisplay => $"確認済みの {UnregisteredSongs.Count} 曲を登録してマスタ更新を続行";
    public string UnregisteredSummary => $"公式 mlist 一致: {UnregisteredSongs.Count(s => s.Song.OfficialExactMatch)} 曲　 /　" +
        $"類似既存曲なし: {UnregisteredSongs.Count(s => s.Song.SimilarExistingSongs.Length == 0)} 曲　 /　" +
        $"GP 対象: {UnregisteredSongs.Count(s => s.Song.GrandPrixPlayAvailable)} 曲";

    private void SetUnregisteredSongs(UnregisteredSongReport? report)
    {
        foreach (var row in UnregisteredSongs) row.PropertyChanged -= RegistryRowChanged;
        UnregisteredSongs.Clear();
        if (report is not null)
            foreach (var song in report.Songs)
            {
                var row = new UnregisteredSongReviewRow(song, report.ExistingSongs);
                row.PropertyChanged += RegistryRowChanged;
                UnregisteredSongs.Add(row);
            }
        NotifyRegistryReview();
    }
    private void RegistryRowChanged(object? sender, PropertyChangedEventArgs e) => NotifyRegistryReview();
    private void NotifyRegistryReview()
    {
        foreach (var name in new[] { nameof(HasUnregisteredSongs), nameof(CanRegisterUnregisteredSongs),
            nameof(UnregisteredTitle), nameof(UnregisteredSelectionDisplay), nameof(RegisterUnregisteredButtonDisplay), nameof(UnregisteredSummary), nameof(HasUnregisteredAttention) })
            OnPropertyChanged(name);
    }
    public void CancelUnregisteredReview()
    {
        if (IsBusy) return;
        SetUnregisteredSongs(null);
        StatusTitle = "未登録曲の確認をキャンセル";
        StatusMessage = "登録簿と既存 master DB は変更していません。";
    }
    public async Task RegisterUnregisteredSongsAsync(CancellationToken cancellationToken = default)
    {
        if (!CanRegisterUnregisteredSongs) throw new InvalidOperationException("全曲の登録方法と紐付け先を確認してください。");
        var decisions = UnregisteredSongs.Select(s => s.Decision).ToArray();
        await UpdateMasterCoreAsync(cancellationToken, decisions);
    }
}
