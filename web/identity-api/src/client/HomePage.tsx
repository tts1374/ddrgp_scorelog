const repositoryUrl = "https://github.com/tts1374/ddrgp_scorelog";
const guideUrl = `${repositoryUrl}/blob/main/docs/user-guide.md`;

const sampleResults = [
  { difficulty: "EXPERT", short: "EXP", level: 15, song: "POSSESSION", score: "991,420", rank: "AAA", clear: "GFC", flare: "IX" },
  { difficulty: "DIFFICULT", short: "DIF", level: 14, song: "量子の海のリントヴルム", score: "998,500", rank: "AAA", clear: "PFC", flare: "EX" },
  { difficulty: "CHALLENGE", short: "CHA", level: 16, song: "ミッドナイト☆WAR", score: "982,110", rank: "AA+", clear: "CLEAR", flare: "VII" },
];

export function HomePage() {
  return <div className="home-page">
    <header className="site-header"><div className="site-header-inner">
      <a className="site-brand" href="/">GP Score Log</a>
      <a className="text-button site-nav-link" href="/my/profile">マイページ</a>
    </div></header>
    <main className="home-shell">
      <section className="home-about" aria-labelledby="home-heading">
        <div className="home-hero-copy">
          <h1 id="home-heading">GP Score Log</h1>
          <p>DDR GRAND PRIX のリザルト画面を自動で読み取り、PC にプレー記録を保存する Windows 用アプリです。自己ベスト・プレー履歴・フレアスキルを振り返ったり、希望すれば自己ベストを Web で共有できます。</p>
          <p className="home-note">Windows 11・グランプリプレー・1280×720に対応</p>
          <nav className="home-links" aria-label="利用を始める">
            <a className="home-cta-primary" href={`${repositoryUrl}/releases/latest`}>アプリをダウンロード</a>
            <a className="home-cta-secondary" href={guideUrl}>利用ガイド</a>
            <a className="home-cta-link" href="#getting-started">はじめる手順を見る</a>
          </nav>
        </div>
        <div className="home-preview-box" role="group" aria-label="記録されるデータのイメージ">
          <div className="home-preview-header">
            <strong>記録されるデータのイメージ（表示例）</strong>
            <span>SCORE · RANK · CLEAR · FLARE</span>
          </div>
          {sampleResults.map(({ difficulty, short, level, song, score, rank, clear, flare }) => (
            <div className="home-preview-row" data-difficulty={difficulty} key={song}>
              <span className="diff-bar" aria-hidden="true" />
              <div>
                <strong className="music-title">{song}</strong>
                <div className="chart-label">
                  <span className={`difficulty-badge diff-${short.toLowerCase()}`} title={difficulty}>{short}</span>
                  <span className="chart-meta">Lv.{level}</span>
                </div>
              </div>
              <div className="home-preview-results">
                <div className="score-rank">
                  <strong className="score-number">{score}</strong>
                  <span className="result-badge rank-inline" data-kind="rank" data-value={rank}>{rank}</span>
                </div>
                <div className="home-preview-badges">
                  <span className="clear-lamp-pill"><span className="clear-lamp" data-value={clear} aria-hidden="true" />{clear}</span>
                  <span className="result-badge" data-kind="flare" data-value={flare}>FLARE {flare}</span>
                </div>
              </div>
            </div>
          ))}
        </div>
      </section>
      <section className="home-section" id="getting-started" aria-labelledby="getting-started-heading">
        <h2 id="getting-started-heading">はじめる手順</h2>
        <ol className="home-steps-grid" role="list">
          <li className="home-card"><span className="home-step-index">STEP 01</span><strong>アプリを準備する</strong>
            <p>セットアップファイルをインストールして GP Score Log を起動します。DDR GRAND PRIX は 1280×720（グランプリプレー）でプレーします。</p>
          </li>
          <li className="home-card"><span className="home-step-index">STEP 02</span><strong>普段どおりプレーする</strong>
            <p>ゲーム画面を自動で見つけ、リザルトが出ると自己ベストやプレー履歴に自動で記録します。自動で始まらない場合は「監視開始」を押します。</p>
          </li>
          <li className="home-card"><span className="home-step-index">STEP 03</span><strong>必要なら Web に公開する</strong>
            <p>設定の「アカウントを作成・引き継ぐ」から Google で連携し、Web とアプリのコードを確認して連携を終えると、この PC の自己ベストが公開ページへ反映されます。</p>
          </li>
        </ol>
      </section>
      <div className="home-compare">
        <article className="home-card" aria-labelledby="app-features-heading">
          <h2 id="app-features-heading">PC アプリでできること</h2>
          <ul className="home-scope-list">
            <li>レベル別・バージョン別・曲名検索・目標別の自己ベスト管理</li>
            <li>全プレー履歴の確認（MARVELOUS〜MISS の判定内訳つき）</li>
            <li>譜面ごとのスコア推移グラフとフレアスキル対象一覧</li>
            <li>リザルト画像からの手動取り込みや、バックアップの保存・復元</li>
          </ul>
        </article>
        <article className="home-card" aria-labelledby="web-features-heading">
          <h2 id="web-features-heading">Web でできること</h2>
          <ul className="home-scope-list">
            <li>公開 URL の共有（ログイン不要でスマホ・PC から閲覧可能）</li>
            <li>SINGLE / DOUBLE 別の自己ベストとフレアスキル表示</li>
            <li>マイページでの公開プレーヤー名変更・公開記録削除・アカウント削除</li>
          </ul>
          <p className="home-scope-note">Web に送られるのは自動記録した自己ベストのみです。リザルト画像から追加した記録や、バックアップから復元した記録は PC 内に留まります。</p>
        </article>
      </div>
    </main>
    <footer className="site-footer"><div className="site-header-inner">
      <span>GP Score Log</span>
      <nav aria-label="関連リンク"><a href={guideUrl}>利用ガイド</a><a href={repositoryUrl}>GitHub</a></nav>
    </div></footer>
  </div>;
}
