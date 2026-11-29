import {
  useEffect,
  useId,
  useRef,
  useState,
  type RefObject,
} from "react";
import { completedFlareSkill, flareCategory, flareSkillProgress, type FlareCategory } from "../public-domain";
import { fetchBests, fetchFlareSkill } from "./api";
import type {
  Difficulty,
  PageState,
  PublicBestItem,
  PublicBestsResponse,
  PublicFlareResponse,
  PublicPlayer,
  PublicStyle,
} from "./types";
import { defaultLevel, pageStateSearch, readPageState } from "./url-state";

const numberFormat = new Intl.NumberFormat("ja-JP");
const dateFormat = new Intl.DateTimeFormat("ja-JP", {
  year: "numeric", month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit",
});
const versions = [
  "DDR GRAND PRIX", "DanceDanceRevolution WORLD", "DanceDanceRevolution A3",
  "DanceDanceRevolution A20 PLUS", "DanceDanceRevolution A20", "DanceDanceRevolution A",
  "DanceDanceRevolution (2014)", "DanceDanceRevolution (2013)", "DDR X3 VS 2ndMIX",
  "DDR X2", "DDR X", "DDR SuperNOVA 2", "DDR SuperNOVA", "DDR EXTREME", "DDRMAX2",
  "DDRMAX", "DDR 5thMIX", "DDR 4thMIX", "DDR 3rdMIX", "DDR 2ndMIX", "DDR 1st",
];
const difficultyClasses: Record<Difficulty, string> = {
  BEGINNER: "diff-bgn", BASIC: "diff-bas", DIFFICULT: "diff-dif",
  EXPERT: "diff-exp", CHALLENGE: "diff-cha",
};
const rankJapanese: Record<string, string> = {
  NONE: "なし", MERCURY: "水星", VENUS: "金星", EARTH: "地球", MARS: "火星",
  JUPITER: "木星", SATURN: "土星", URANUS: "天王星", NEPTUNE: "海王星",
  SUN: "太陽", WORLD: "世界",
};

function LoadingState({ label = "Player Dataを読み込んでいます" }: { label?: string }) {
  return <div className="state-screen" aria-live="polite"><div className="skeleton-stack" aria-label={label}>
    <div className="skeleton-line" /><div className="skeleton-line short" />
    <div className="skeleton-block" /><div className="skeleton-block" />
  </div></div>;
}

function ErrorState({ onRetry }: { onRetry: () => void }) {
  return <div className="state-screen" role="alert"><div className="state-content">
    <h2>公開データを読み込めませんでした</h2>
    <p>通信状態を確認して、もう一度お試しください。</p>
    <button className="text-button" type="button" onClick={onRetry}>もう一度読み込む</button>
  </div></div>;
}

const categories = ["CLASSIC", "WHITE", "GOLD"] as const;
const rankGroups = [
  ["AAA", "AAA〜A-", "金"], ["B+", "B+〜B-", "水"], ["C+", "C+〜C-", "桃"],
  ["D+", "D+〜D", "赤"], ["E", "E", "灰"],
];
const clears = ["MFC", "PFC", "GFC", "FC", "CLEAR", "FAILED"];
const flares = ["I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "EX"];
const ranges = { CLASSIC: "1st〜X3 VS 2ndMIX", WHITE: "2013〜A", GOLD: "A20〜WORLD" };
const playStyle = { SP: "SINGLE", DP: "DOUBLE" };
const viewLabels = { best: "自己ベスト", flare: "フレアスキル" };
const modeLabels = { level: "レベル", version: "バージョン", title: "曲名" };
const quickFilters = { all: "すべて", aaa: "AAA のみ", fc: "FC 以上", flare9: "FLARE IX / EX" };
type QuickFilter = keyof typeof quickFilters;
type StyleSummary = PublicPlayer["styles"]["SP"];
const format = (value: number) => numberFormat.format(value);

function useMediaQuery(query: string): boolean {
  const [matches, setMatches] = useState(() => window.matchMedia?.(query).matches ?? false);
  useEffect(() => {
    const media = window.matchMedia?.(query);
    if (!media) return;
    const update = () => setMatches(media.matches);
    media.addEventListener("change", update);
    update();
    return () => media.removeEventListener("change", update);
  }, [query]);
  return matches;
}

function Tabs<T extends string>({ label, name, labels, value, onChange }: {
  label: string;
  name: string;
  labels: Record<T, string>;
  value: T;
  onChange: (value: T) => void;
}) {
  const options = Object.keys(labels) as T[];
  return <div className={`${name}-tabs player-tabs`} role="tablist" aria-label={label}>
    {options.map((option, index) => <button key={option} type="button" role="tab"
      id={`${name}-tab-${option}`} aria-controls={`${name}-panel`}
      aria-selected={value === option} tabIndex={value === option ? 0 : -1}
      onClick={() => onChange(option)}
      onKeyDown={(event) => {
        const last = options.length - 1;
        const next = { ArrowLeft: index === 0 ? last : index - 1,
          ArrowRight: index === last ? 0 : index + 1, Home: 0, End: last }[event.key];
        if (next === undefined) return;
        event.preventDefault();
        const tab = options[next];
        document.getElementById(`${name}-tab-${tab}`)?.focus();
        onChange(tab);
      }}
    >{labels[option]}</button>)}
  </div>;
}

function InfoPop({ label, children }: { label: string; children: string }) {
  const pop = useRef<HTMLDetailsElement>(null);
  const summary = useRef<HTMLElement>(null);
  useEffect(() => {
    const closeOutside = (event: MouseEvent) => {
      const details = pop.current;
      if (details?.open && event.target instanceof Node && !details.contains(event.target)) details.open = false;
    };
    const closeOnEscape = (event: KeyboardEvent) => {
      const details = pop.current;
      if (event.key === "Escape" && details?.open && !event.defaultPrevented && !document.querySelector("dialog[open]")) {
        details.open = false;
        summary.current?.focus();
      }
    };
    document.addEventListener("click", closeOutside);
    document.addEventListener("keydown", closeOnEscape);
    return () => {
      document.removeEventListener("click", closeOutside);
      document.removeEventListener("keydown", closeOnEscape);
    };
  }, []);
  return <details className="info-pop" aria-label={label} ref={pop}>
    <summary aria-label={label} ref={summary}>i</summary><div className="info-pop-body">{children}</div>
  </details>;
}

function SegmentedBar({ className, total, segments }: {
  className: string;
  total: number;
  segments: Array<{ amount: number; color: string }>;
}) {
  let offset = 0;
  return <svg className={className} viewBox="0 0 100 9" preserveAspectRatio="none" aria-hidden="true">
    {segments.map(({ amount, color }) => {
      const width = total > 0 ? amount / total * 100 : 0;
      const x = offset;
      offset += width;
      return <rect key={color} x={x} y={0} width={width} height={9} className={color} />;
    })}
  </svg>;
}

function FlareRankName({ rank }: { rank: StyleSummary["flare_skill"]["rank"] }) {
  return <strong className="flare-rank-name" data-rank={rank.main}>
    <span className="flare-rank-main">{rank.main}</span>
    {rank.sub && <span className="flare-rank-sub">{rank.sub}</span>}
  </strong>;
}

function ResultBadge({ value, kind, label, className = "" }: {
  value: string | null;
  kind: "rank" | "flare";
  label?: string;
  className?: string;
}) {
  if (value === null) return <span className="no-best">—</span>;
  return <span className={`result-badge ${className}`.trim()} data-kind={kind} data-value={value}>{label ?? (kind === "flare" ? `FLARE ${value}` : value)}</span>;
}

function ClearLamp({ value }: { value: string | null }) {
  if (value === null) return <span className="no-best">—</span>;
  const label = value === "FULL COMBO" ? "FC" : value;
  return <span className="clear-lamp-pill"><span className="clear-lamp" aria-hidden="true" data-value={label} />{label}</span>;
}

function ColorLegend({ dialogRef, onClose }: { dialogRef: RefObject<HTMLDialogElement | null>; onClose: () => void }) {
  return <dialog className="color-legend-dialog" ref={dialogRef} role="dialog" aria-modal="true"
    aria-labelledby="color-legend-modal-title"
    onCancel={(event) => { event.preventDefault(); onClose(); }}
    onKeyDown={(event) => {
      if (event.key === "Escape") {
        event.preventDefault();
        onClose();
      }
      // The close button is the sole tab stop inside the dialog.
      if (event.key === "Tab") {
        event.preventDefault();
        event.currentTarget.querySelector("button")?.focus();
      }
    }}
    onClick={(event) => { if (event.target === event.currentTarget) onClose(); }}
  >
    <div className="modal-card color-legend">
      <div className="legend-header">
        <h2 className="color-legend-title" id="color-legend-modal-title">色の見方</h2>
        <button className="text-button" type="button" onClick={onClose}>閉じる</button>
      </div>
      <dl>
        <div className="color-legend-group"><dt>RANK</dt><dd className="color-legend-items">
          {rankGroups.map(([value, label, color]) => <span className="color-legend-item" key={value}>
            <ResultBadge value={value} kind="rank" label={label} /><span className="player-caption">{color}</span>
          </span>)}
        </dd></div>
        <div className="color-legend-group"><dt>CLEAR</dt><dd className="color-legend-items">
          {clears.map((clear) => <span className="result-badge" data-kind="clear" data-value={clear} key={clear}>
            <span className="clear-lamp" aria-hidden="true" data-value={clear} />{clear}
          </span>)}
        </dd></div>
        <div className="color-legend-group"><dt>FLARE</dt><dd className="color-legend-items">
          {flares.map((flare) => <ResultBadge key={flare} value={flare} kind="flare" label={flare} />)}
        </dd></div>
        <div className="color-legend-group"><dt>フレアスキルカテゴリ</dt><dd className="color-legend-items">
          {categories.map((category) => <span className="color-legend-item" key={category}>
            <span className="flare-category-swatch" data-flare-category={category.toLowerCase()} aria-hidden="true" />
            {category}（{ranges[category]}）
          </span>)}
        </dd></div>
      </dl>
    </div>
  </dialog>;
}

function PlayerBanner({ player, selectedStyle, onStyleChange }: {
  player: PublicPlayer;
  selectedStyle: PublicStyle;
  onStyleChange: (style: PublicStyle) => void;
}) {
  const [copyMessage, setCopyMessage] = useState("");
  const copyTimeout = useRef<number | undefined>(undefined);
  const legendTrigger = useRef<HTMLButtonElement>(null);
  const legend = useRef<HTMLDialogElement>(null);
  const { flare_skill: flare, published_best_count, aaa_count, fc_plus_count } = player.styles[selectedStyle];
  const updatedAt = player.public_bests_updated_at === null ? "まだありません" : dateFormat.format(new Date(player.public_bests_updated_at));
  useEffect(() => () => window.clearTimeout(copyTimeout.current), []);

  const copyUrl = async () => {
    try {
      if (!navigator.clipboard?.writeText) throw new Error("Clipboard unavailable");
      await navigator.clipboard.writeText(window.location.href);
      setCopyMessage("公開URLをコピーしました");
    } catch {
      setCopyMessage("URLをコピーできませんでした");
    }
    window.clearTimeout(copyTimeout.current);
    copyTimeout.current = window.setTimeout(() => setCopyMessage(""), 3500);
  };
  return <section className="dossier-banner" aria-labelledby="player-name">
    <div className="dossier-identity">
      <h1 className="dossier-name" id="player-name">{player.display_name}</h1>
      <div className="style-switch" role="group" aria-label="プレイスタイル">
        {(["SP", "DP"] as const).map((value) => <button type="button" aria-pressed={selectedStyle === value}
          key={value} onClick={() => onStyleChange(value)}>{playStyle[value]}</button>)}
      </div>
      <div className="dossier-controls">
        <span className="player-caption">最終更新：{updatedAt}</span>
        <button className="text-button" type="button" onClick={() => void copyUrl()}>URLをコピー</button>
        <button className="text-button" type="button" ref={legendTrigger} onClick={() => {
          const dialog = legend.current;
          if (!dialog) return;
          if (typeof dialog.showModal === "function") dialog.showModal();
          else dialog.open = true;
          dialog.querySelector("button")?.focus();
        }}>色の見方</button>
        <span className="copy-status player-caption" role="status" aria-live="polite">{copyMessage}</span>
      </div>
    </div>
    <div className="dossier-kpis">
      <div className="dossier-kpi">
        <span className="player-caption">フレアスキル</span>
        <div className="kpi-flare-value"><FlareRankName rank={flare.rank} /><strong>{format(flare.total)}</strong></div>
        <SegmentedBar className="category-mini-bar" total={flare.total} segments={categories.map((category) => ({
          color: `segment-${category.toLowerCase()}`, amount: flare.categories[category].total,
        }))} />
        <span className="player-caption">{categories.map((category) => `${category[0]} ${format(flare.categories[category].total)}`).join(" · ")}</span>
      </div>
      <div className="dossier-kpi">
        <span className="player-caption">公開譜面</span>
        <strong className="kpi-chart-count">{format(published_best_count)}</strong>
        <span className="player-caption">AAA {format(aaa_count ?? 0)} · FC+ {format(fc_plus_count ?? 0)}</span>
      </div>
    </div>
    <ColorLegend dialogRef={legend} onClose={() => {
      const dialog = legend.current;
      if (!dialog?.open) return;
      if (typeof dialog.close === "function") dialog.close();
      else dialog.open = false;
      legendTrigger.current?.focus();
    }} />
  </section>;
}

function ScopeRail({ state, setState, levels, mobile }: {
  state: PageState;
  setState: (patch: Partial<PageState>) => void;
  levels: StyleSummary["levels"];
  mobile: boolean;
}) {
  const levelChoices = levels.some((row) => row.level === state.level)
    ? [...levels] : [...levels, { level: state.level, active_chart_count: 0, active_published_best_count: 0 }];
  levelChoices.sort((a, b) => b.level - a.level);
  const versionChoices = versions.includes(state.version) ? versions : [state.version, ...versions];

  return <aside className="scope-rail">
    <header className="player-heading"><h2>探し方</h2>
      <InfoPop label="レベル別進捗について">現行譜面のうち、自己ベストを公開済みの譜面数を表示します。収録終了譜面は集計から除きます。</InfoPop>
    </header>
    <Tabs label="探索方法" name="browse" labels={modeLabels} value={state.mode} onChange={(mode) => setState({ mode })} />
    <div className="scope-options" role="tabpanel" id="browse-panel" aria-labelledby={`browse-tab-${state.mode}`}>
      {state.mode === "level" && (mobile
        ? <select className="player-select" aria-label="レベル" value={state.level} onChange={(event) => setState({ level: Number(event.target.value) })}>
          {levelChoices.map(({ level, active_chart_count: total, active_published_best_count: done }) => <option value={level} key={level}>Lv.{level}（{done} / {total} 譜面）</option>)}
        </select>
        : <div className="level-rail-list" role="group" aria-label="レベル">
          {levelChoices.map(({ level, active_chart_count: total, active_published_best_count: done }) => <button
            type="button" aria-pressed={state.level === level} aria-label={`Lv.${level}（${done} / ${total} 譜面）`}
            key={level} onClick={() => setState({ level })}
          >
            <strong>Lv.{level}</strong><progress className="progress-track" aria-hidden="true" max={total || 1} value={done} />
            <span className="level-count">{done}/{total}</span>
          </button>)}
        </div>)}
      {state.mode === "version" && (mobile
        ? <select className="player-select" aria-label="バージョン" value={state.version} onChange={(event) => setState({ version: event.target.value })}>
          {versionChoices.map((version) => <option key={version}>{version}</option>)}
        </select>
        : <div className="ver-rail-list" role="group" aria-label="バージョン">
          {versionChoices.map((version) => <button type="button" aria-pressed={state.version === version} key={version}
            onClick={() => setState({ version })}>{version}</button>)}
        </div>)}
      {state.mode === "title" && <>
        <input className="player-search" type="search" aria-label="曲名" maxLength={100} placeholder="曲名で検索"
          value={state.q} onChange={(event) => setState({ q: event.target.value })} />
        <p className="player-caption">入力すると<span className="pane-direction">右の</span>一覧をすぐ絞り込みます。</p>
      </>}
    </div>
  </aside>;
}

function ChartLabel({ item }: { item: Pick<PublicBestItem, "difficulty" | "level" | "is_removed"> }) {
  return <span className="chart-label">
    <span className={`difficulty-badge ${difficultyClasses[item.difficulty]}`}>{difficultyClasses[item.difficulty].slice(5).toUpperCase()}</span>
    <span className="chart-meta">Lv.{item.level}</span>
    {item.is_removed && <span className="availability-badge">収録終了</span>}
  </span>;
}

function ScoreRank({ best }: { best: PublicBestItem["best"] }) {
  return <span className="score-rank">
    {best ? <>
      <strong className="score-number">{format(best.score)}</strong>
      <ResultBadge kind="rank" className="rank-inline" value={best.rank} />
    </> : <span className="no-best">—</span>}
  </span>;
}

function BestDetails({ item, category, points, mobile = false }: {
  item: PublicBestItem;
  category: FlareCategory | null;
  points: number | null;
  mobile?: boolean;
}) {
  return <div className="best-details">
    {!mobile && <>
      <strong className="detail-title">{item.title}</strong>
      <span>{item.artist}</span>
    </>}
    <span>初出：{item.version}</span>
    {item.is_removed && <span>収録終了</span>}
    <span>フレアスキル枠：{category ?? "対象外"}</span>
    <span>算出ポイント：{points === null ? "—" : `${format(points)} pt`}</span>
  </div>;
}

function BestRow({ item, mobile }: { item: PublicBestItem; mobile: boolean }) {
  const [open, setOpen] = useState(false);
  const drawerId = useId();
  const category = item.flare_category !== undefined ? item.flare_category : flareCategory(item.version);
  const rank = item.best?.flare_rank;
  const points = !item.is_removed && rank && category !== null ? completedFlareSkill(item.level, rank) : null;
  const exScore = item.best ? <strong className="ex-number">{format(item.best.ex_score)}</strong> : <span className="no-best">—</span>;
  const clear = <ClearLamp value={item.best?.clear_type ?? null} />;
  const flare = <ResultBadge kind="flare" value={rank ?? null} />;
  const toggle = () => setOpen((current) => !current);

  if (mobile) return <article className="mobile-best-card" data-difficulty={item.difficulty}>
    <strong className="music-title">{item.title}</strong>
    <span className="music-artist">{item.artist} · {item.version}</span>
    <ChartLabel item={item} />
    <div className="mobile-score-grid">
      <div><span className="player-caption">SCORE / RANK</span><ScoreRank best={item.best} /></div>
      <div><span className="player-caption">EX SCORE</span>
        <span className="mobile-ex-value">{exScore}
          <span className="player-caption"> · {points === null ? "—" : `${format(points)} pt`}</span>
        </span>
      </div>
    </div>
    <div className="mobile-result-line">
      <div className="mobile-result-badges">{clear}{flare}</div>
      <button type="button" className="text-button row-expand-trigger" aria-label={`${item.title}の詳細`}
        aria-expanded={open} aria-controls={drawerId} onClick={toggle}>詳細 {open ? "−" : "＋"}</button>
    </div>
    <div className="mobile-detail" id={drawerId} hidden={!open}>
      {open && <BestDetails item={item} category={category} points={points} mobile />}
    </div>
  </article>;

  return <>
    <tr className="score-row" data-expanded={open} data-difficulty={item.difficulty} onClick={(event) => {
      if (!(event.target instanceof Element && event.target.closest("button"))) toggle();
    }}>
      <td><div className="score-song">
        <span className="diff-bar" aria-hidden="true" />
        <div className="score-song-stack">
          <button type="button" className="row-expand-trigger" aria-expanded={open} aria-controls={drawerId} onClick={toggle}>
            <span className="music-title" title={item.title}>{item.title}</span>
            <span aria-hidden="true">{open ? "−" : "＋"}</span>
          </button>
          <span className="music-artist" title={item.artist}>{item.artist}</span>
        </div>
      </div></td>
      <td><ChartLabel item={item} /></td>
      <td><ScoreRank best={item.best} /></td>
      <td>{exScore}</td>
      <td>{clear}</td>
      <td>{flare}</td>
    </tr>
    <tr className="detail-drawer" id={drawerId} hidden={!open}><td colSpan={6}>
      {open && <BestDetails item={item} category={category} points={points} />}
    </td></tr>
  </>;
}

function LevelAttainment({ level }: { level: StyleSummary["levels"][number] | undefined }) {
  const segments = [
    { label: "AAA", color: "segment-aaa", amount: level?.aaa_count ?? 0 },
    { label: "AA帯", color: "segment-aa", amount: level?.aa_count ?? 0 },
    { label: "A以下", color: "segment-a-below", amount: level?.a_or_below_count ?? 0 },
    { label: "未記録", color: "segment-unplayed", amount: (level?.active_chart_count ?? 0) - (level?.active_published_best_count ?? 0) },
  ];
  return <div className="level-attainment">
    <SegmentedBar className="attainment-bar" total={level?.active_chart_count ?? 0} segments={segments} />
    <ul className="attainment-legend" aria-label="レベル別達成状況">
      {segments.map(({ label, color, amount }) => <li key={label}><span className={color} aria-hidden="true" />{label} {format(amount)}</li>)}
    </ul>
  </div>;
}

function matchesFilter(item: PublicBestItem, filter: QuickFilter): boolean {
  if (filter === "all") return true;
  if (!item.best) return false;
  if (filter === "aaa") return item.best.rank === "AAA";
  if (filter === "fc") return ["MFC", "PFC", "GFC", "FC", "FULL COMBO"].includes(item.best.clear_type);
  return item.best.flare_rank === "IX" || item.best.flare_rank === "EX";
}

function BestView({ state, setState, levels, mobile, response, loading, error, retry, loadMore, loadingMore, moreError }: {
  state: PageState;
  setState: (patch: Partial<PageState>) => void;
  levels: StyleSummary["levels"];
  mobile: boolean;
  response: PublicBestsResponse | null;
  loading: boolean;
  error: boolean;
  retry: () => void;
  loadMore: () => void;
  loadingMore: boolean;
  moreError: boolean;
}) {
  const [filter, setFilter] = useState<QuickFilter>("all");
  const level = levels.find((row) => row.level === state.level);
  const summary = (state.mode === "level" ? level : undefined) ?? response?.summary;
  const query = state.q.trim();
  const context = state.mode === "level" ? `Lv.${state.level}`
    : state.mode === "version" ? state.version : query ? `「${query}」` : "全譜面";
  const items = response?.items ?? [];
  const filtered = items.filter((item) => matchesFilter(item, filter));
  const hasMore = response?.next_cursor != null;
  const empty = filter === "all" ? "条件に一致する自己ベストの対象譜面はありません" : <>
    <span>読み込み済みの譜面に該当する記録はありません</span>
    <button type="button" className="text-button" onClick={() => setFilter("all")}>フィルターを解除</button>
  </>;

  return <div className="bests-workspace">
    <ScopeRail state={state} setState={setState} levels={levels} mobile={mobile} />
    <section className="best-results" aria-labelledby="scope-title">
      <div className="scope-summary">
        <div className="scope-summary-top">
          <div>
            <div className="player-heading"><h2 id="scope-title">{context}</h2>
              <InfoPop label="自己ベスト一覧について">SCORE / EX SCORE / CLEAR / FLAREは、それぞれの最高記録です。異なるプレーの記録が表示される場合があります。「—」は公開された記録がないことを表し、未プレーを意味しません。</InfoPop>
            </div>
            <p className="result-count">
              {summary ? `公開記録 ${format(summary.active_published_best_count)} / ${format(summary.active_chart_count)} 譜面`
                : `${format(items.length)}譜面`}
              {filter !== "all" && <span>表示中 {format(filtered.length)} / {format(items.length)}件</span>}
            </p>
          </div>
          <label className="player-sort">並び順<select className="player-select" aria-label="並び順"
            value={state.sort} onChange={(event) => setState({ sort: event.target.value as PageState["sort"] })}>
            <option value="score_desc">SCORE 高い順</option><option value="score_asc">SCORE 低い順</option>
            <option value="ex_score_desc">EX SCORE 高い順</option><option value="title_asc">曲名 昇順</option>
            <option value="level_asc">レベル 昇順</option>
          </select></label>
        </div>
        {state.mode === "level" && <LevelAttainment level={level} />}
        <div className="filter-chips" role="group" aria-label="クイックフィルター">
          {(Object.keys(quickFilters) as QuickFilter[]).map((choice) => <button type="button"
            key={choice} aria-pressed={filter === choice} onClick={() => setFilter(choice)}>{quickFilters[choice]}</button>)}
        </div>
        {filter !== "all" && hasMore && <p className="player-caption">読み込み済みの譜面を絞り込んでいます。「続きを見る」で追加できます。</p>}
      </div>
      {loading ? <LoadingState label="自己ベストを読み込んでいます" /> : error ? <ErrorState onRetry={retry} /> : <>
        {mobile ? <div className="mobile-best-list">
          {filtered.length > 0 ? filtered.map((item) => <BestRow item={item} mobile key={item.chart_id} />) : <div className="empty-row">{empty}</div>}
        </div> : <div className="table-card"><table className="w-table">
          <colgroup><col className="col-song" /><col className="col-chart" /><col className="col-score" />
            <col className="col-ex" /><col className="col-clear" /><col className="col-flare" /></colgroup>
          <thead><tr>
            <th scope="col">曲名<span>（クリックで詳細）</span></th><th scope="col">譜面</th>
            <th scope="col">SCORE / RANK</th><th scope="col">EX SCORE</th><th scope="col">CLEAR</th><th scope="col">FLARE</th>
          </tr></thead>
          <tbody>{filtered.length > 0 ? filtered.map((item) => <BestRow item={item} mobile={false} key={item.chart_id} />)
            : <tr className="empty-row"><td colSpan={6}>{empty}</td></tr>}</tbody>
        </table></div>}
        {hasMore && <div className="load-more">
          {moreError && <p role="alert">続きを読み込めませんでした。通信状態を確認して、もう一度お試しください。</p>}
          <button className="text-button" type="button" disabled={loadingMore} onClick={loadMore}>{loadingMore ? "読み込み中…" : moreError ? "続きをもう一度読み込む" : "続きを見る"}</button>
        </div>}
      </>}
    </section>
  </div>;
}

function FlareView({ state, mobile, response, loading, error, retry }: {
  state: PageState;
  mobile: boolean;
  response: PublicFlareResponse | null;
  loading: boolean;
  error: boolean;
  retry: () => void;
}) {
  const [expanded, setExpanded] = useState<FlareCategory[]>([]);
  const [filter, setFilter] = useState<FlareCategory | "all">("all");
  if (loading) return <LoadingState label="フレアスキルを読み込んでいます" />;
  if (error || response === null) return <ErrorState onRetry={retry} />;
  const { nextRank, remaining, progress, span } = flareSkillProgress(response.total);
  const visibleCategories = mobile && filter !== "all"
    ? response.categories.filter(({ category }) => category === filter) : response.categories;

  return <section aria-label="フレアスキルの内訳">
    <div className="flare-progress-card">
      <div>
        <h2>{playStyle[state.style]} フレアスキルランク</h2>
        <FlareRankName rank={response.rank} />
        <span className="player-caption">{rankJapanese[response.rank.main] ?? response.rank.main}</span>
      </div>
      <div className="flare-progress-metric">
        <div className="flare-progress-header">
          <div className="flare-progress-total">
            <span className="player-caption">トータル</span>
            <strong className="flare-total-value">{format(response.total)}</strong>
          </div>
          <span id="flare-progress-label">{nextRank
            ? `次のランク ${nextRank.main}${nextRank.sub ?? ""} まであと ${format(remaining)} pt`
            : "最高ランク到達済み"}</span>
        </div>
        <progress className="progress-track" aria-labelledby="flare-progress-label" max={span} value={progress} />
        <div className="player-heading">
          <span className="player-caption">CLASSIC / WHITE / GOLD 各上位30譜面の合計から算出</span>
          <InfoPop label="フレアスキル対象楽曲について">GPで公開された自己ベストのFLARE実績から、現在GPでプレー可能な過去AC曲を含めて算出します。ローカルアプリや公式の値とは異なる場合があります。</InfoPop>
        </div>
      </div>
    </div>
    {mobile && <div className="filter-chips flare-filter" role="group" aria-label="フレアスキルカテゴリ">
      {(["all", ...categories] as const).map((choice) => <button type="button" key={choice}
        aria-pressed={filter === choice} onClick={() => setFilter(choice)}>{choice === "all" ? "すべて" : choice}</button>)}
    </div>}
    <div className="flare-grid-3">{visibleCategories.map(({ category, total, target_count, targets }) => {
      const open = expanded.includes(category);
      const shown = open ? targets : targets.slice(0, 10);
      const listId = `flare-targets-${category}`;
      const border = target_count >= 30 ? targets[29] : undefined;
      return <article className="flare-category-panel" data-flare-category={category.toLowerCase()} key={category}>
        <header className="flare-category-header">
          <div><h3 className="flare-category-title">{category}</h3><span className="flare-category-range">{ranges[category]}</span></div>
          <div><div className="flare-category-score">{format(total)} pt</div>
            <span className="flare-category-count">{border ? `30位ボーダー ${format(border.flare_skill)} pt` : `${target_count} / 30 譜面`}</span>
          </div>
        </header>
        <div className="flare-target-list" id={listId}>
          {shown.length === 0 && <p className="empty-row">対象譜面はまだありません</p>}
          {shown.map((target, index) => <div className="flare-target-row" data-difficulty={target.difficulty} key={target.chart_id}>
            <span className="flare-target-rank">{index + 1}</span>
            <div className="flare-target-song">
              <span className="flare-target-title" title={target.title}>{target.title}</span>
              <ChartLabel item={{ ...target, is_removed: false }} />
            </div>
            <div className="flare-target-result"><ResultBadge kind="flare" value={target.flare_rank} />
              <strong className="flare-target-skill">{format(target.flare_skill)} pt</strong>
            </div>
          </div>)}
        </div>
        <footer className="flare-category-footer">
          <span>上位 {shown.length} / {target_count} 譜面</span>
          {targets.length > 10 && <button className="text-button" type="button" aria-expanded={open} aria-controls={listId}
            onClick={() => setExpanded((current) => current.includes(category)
              ? current.filter((value) => value !== category) : [...current, category])}>
            {open ? "折りたたむ" : `全${targets.length}件を見る`}
          </button>}
        </footer>
      </article>;
    })}</div>
  </section>;
}

export function PlayerApp({ player }: { player: PublicPlayer }) {
  const [state, setPageState] = useState(() => readPageState(window.location.search, player));
  const mobile = useMediaQuery("(max-width: 680px)");
  const hasAnyBest = player.styles.SP.published_best_count + player.styles.DP.published_best_count > 0;
  const selectedLevelsRef = useRef({
    SP: defaultLevel(player, "SP"), DP: defaultLevel(player, "DP"), [state.style]: state.level,
  });
  const [bestResponse, setBestResponse] = useState<PublicBestsResponse | null>(null);
  const [bestStatus, setBestStatus] = useState<"idle" | "loading" | "error">("idle");
  const [bestRetry, setBestRetry] = useState(0);
  const [loadingMore, setLoadingMore] = useState(false);
  const [moreError, setMoreError] = useState(false);
  const [flareResponse, setFlareResponse] = useState<PublicFlareResponse | null>(null);
  const [flareStatus, setFlareStatus] = useState<"idle" | "loading" | "error">("idle");
  const [flareRetry, setFlareRetry] = useState(0);
  const bestQueryKey = JSON.stringify([
    state.style, state.mode, state.level, state.version, state.q, state.sort, state.view,
  ]);
  const bestQueryKeyRef = useRef(bestQueryKey);
  bestQueryKeyRef.current = bestQueryKey;
  const bestGenerationRef = useRef(0);
  const loadMoreControllerRef = useRef<AbortController | null>(null);
  const flareRequestKey = `${state.style}:${state.view}`;
  const flareRequestKeyRef = useRef(flareRequestKey);
  flareRequestKeyRef.current = flareRequestKey;
  const flareGenerationRef = useRef(0);

  const stateRef = useRef(state);
  stateRef.current = state;
  const setState = (patch: Partial<PageState>) => {
    const next = { ...stateRef.current, ...patch };
    if (next.style !== stateRef.current.style && patch.level === undefined) {
      next.level = selectedLevelsRef.current[next.style];
    }
    if (pageStateSearch(next) === pageStateSearch(stateRef.current)) return;
    history[Object.keys(patch).every((key) => key === "q") ? "replaceState" : "pushState"](
      null, "", `${window.location.pathname}${pageStateSearch(next)}`,
    );
    selectedLevelsRef.current[next.style] = next.level;
    stateRef.current = next;
    setPageState(next);
  };
  useEffect(() => {
    history.replaceState(null, "", `${window.location.pathname}${pageStateSearch(stateRef.current)}`);
  }, []);
  useEffect(() => {
    const restore = () => {
      const restored = readPageState(window.location.search, player);
      selectedLevelsRef.current[restored.style] = restored.level;
      stateRef.current = restored;
      setPageState(restored);
    };
    window.addEventListener("popstate", restore);
    return () => window.removeEventListener("popstate", restore);
  }, [player]);

  useEffect(() => {
    const generation = ++bestGenerationRef.current;
    loadMoreControllerRef.current?.abort();
    loadMoreControllerRef.current = null;
    setLoadingMore(false);
    setMoreError(false);
    if (!hasAnyBest || state.view !== "best") return;
    const controller = new AbortController();
    setBestStatus("loading");
    setBestResponse(null);
    void fetchBests(player.public_player_id, state, null, controller.signal)
      .then((response) => {
        if (bestGenerationRef.current !== generation || bestQueryKeyRef.current !== bestQueryKey) return;
        setBestResponse(response);
        setBestStatus("idle");
      })
      .catch((error: unknown) => {
        if (bestGenerationRef.current === generation && bestQueryKeyRef.current === bestQueryKey &&
            !(error instanceof DOMException && error.name === "AbortError")) setBestStatus("error");
      });
    return () => {
      controller.abort();
      loadMoreControllerRef.current?.abort();
      loadMoreControllerRef.current = null;
    };
  }, [player.public_player_id, bestQueryKey, bestRetry, state.view, hasAnyBest]);

  useEffect(() => {
    const generation = ++flareGenerationRef.current;
    if (!hasAnyBest || state.view !== "flare") return;
    const controller = new AbortController();
    setFlareStatus("loading");
    setFlareResponse(null);
    void fetchFlareSkill(player.public_player_id, state.style, controller.signal)
      .then((response) => {
        if (flareGenerationRef.current !== generation || flareRequestKeyRef.current !== flareRequestKey) return;
        setFlareResponse(response);
        setFlareStatus("idle");
      })
      .catch((error: unknown) => {
        if (flareGenerationRef.current === generation && flareRequestKeyRef.current === flareRequestKey &&
            !(error instanceof DOMException && error.name === "AbortError")) setFlareStatus("error");
      });
    return () => controller.abort();
  }, [player.public_player_id, flareRequestKey, flareRetry, hasAnyBest]);

  const loadMore = async () => {
    if (bestResponse?.next_cursor === null || bestResponse === null ||
        loadMoreControllerRef.current !== null) return;
    const cursor = bestResponse.next_cursor;
    const generation = bestGenerationRef.current;
    const controller = new AbortController();
    loadMoreControllerRef.current = controller;
    setLoadingMore(true);
    setMoreError(false);
    try {
      const next = await fetchBests(player.public_player_id, state, cursor, controller.signal);
      if (bestGenerationRef.current !== generation || bestQueryKeyRef.current !== bestQueryKey) return;
      setBestResponse((current) => current?.next_cursor === cursor
        ? { ...next, items: [...current.items, ...next.items] }
        : current);
    } catch {
      if (!controller.signal.aborted && bestGenerationRef.current === generation &&
          bestQueryKeyRef.current === bestQueryKey) setMoreError(true);
    } finally {
      if (loadMoreControllerRef.current === controller) loadMoreControllerRef.current = null;
      if (bestGenerationRef.current === generation && bestQueryKeyRef.current === bestQueryKey) {
        setLoadingMore(false);
      }
    }
  };

  return <div className="public-player-page">
    <header className="site-header"><div className="site-header-inner"><a className="site-brand" href="/">GP Score Log</a><a className="text-button site-nav-link" href="/my/profile">マイページ</a></div></header>
    <main className="page-shell">
      <PlayerBanner player={player} selectedStyle={state.style} onStyleChange={(style) => setState({ style })} />
      <div className="dossier-toolbar">
        <Tabs label="Player Data" name="view" labels={viewLabels} value={state.view} onChange={(view) => setState({ view })} />
        {!mobile && hasAnyBest && <span className="player-caption">{state.view === "best"
          ? <><span className="pane-direction">左の</span>レベル進捗から譜面を切り替えられます</>
          : "カテゴリ別上位30譜面の内訳を表示しています"}</span>}
      </div>
      <div role="tabpanel" id="view-panel" aria-labelledby={`view-tab-${state.view}`}>
        {!hasAnyBest ? <section className="state-screen"><div className="state-content">
          <h2>自己ベストはまだありません</h2><p>このPlayerの自己ベストが同期されると、Player Dataに表示されます。</p>
        </div></section> : state.view === "best" ? <BestView
          state={state} setState={setState} levels={player.styles[state.style].levels} mobile={mobile}
          response={bestResponse} loading={bestStatus === "loading"} error={bestStatus === "error"}
          retry={() => setBestRetry((value) => value + 1)} loadMore={() => void loadMore()} loadingMore={loadingMore} moreError={moreError}
        /> : <FlareView key={state.style} state={state} mobile={mobile} response={flareResponse}
          loading={flareStatus === "loading" || (flareStatus !== "error" && flareResponse?.style !== state.style)}
          error={flareStatus === "error"}
          retry={() => setFlareRetry((value) => value + 1)} />}
      </div>
    </main>
    <footer className="site-footer"><div className="site-header-inner">
      <span>GP Score Log</span>
      <nav aria-label="関連リンク">
        <a href="https://github.com/tts1374/ddrgp_scorelog/blob/main/docs/user-guide.md">利用ガイド</a>
        <a href="https://github.com/tts1374/ddrgp_scorelog">GitHub</a>
      </nav>
    </div></footer>
  </div>;
}
