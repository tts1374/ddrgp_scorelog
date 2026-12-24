# DDR GP Master Studio リリース準備ワークフロー仕様

[#314](https://github.com/tts1374/ddrgp_scorelog/issues/314) は、[M5c developer-only collector](../../tools/jacket_catalog_collector/README.md) の画面と後続実装の契約を定義する。画面例は [インタラクティブモック](jacket-catalog-collector-mock.html)、工程とフィールドの正式呼称は [用語集](../design/00_glossary.md) を参照する。以下の「現行」は基準コミット `521ed8f317ba3b372ec0028a89a275d0ecaffe79` の実装を指す。

## 画面遷移とレイアウト

起動時に既定パスの M4 master DB と M5b jacket reference catalog を検査し、Step 1 を開く。左レールで全工程と Library を直接選択できる。工程間移動は選択表示だけを変更する。実行中でも画面は閲覧でき、実行中の操作名を共通ヘッダーに表示する。選択画面の変更でウィンドウ選択、取得、保存、検証を開始しない。HTML の直接表示は `?view=step1|step2|step3|step4|step5|catalog` の各値に対応し、未指定または未知値は Step 1 を開く。

| ビュー | 操作と表示 | 残件表示の正本 |
| --- | --- | --- |
| Step 1 マスタ・公式更新 | `曲情報を更新` と `公式ジャケット情報を更新` を独立した明示操作にする。公式更新は全一覧 HTML を取得し、検証一致した既存画像を再利用する差分更新を既定とする。補助操作 `全件を再取得` は確認ダイアログ承認時のみ全画像を取得する。ボタン列は `WrapPanel` で狭幅時に折り返す。両方式で排他・進捗・取消・失敗時の既存 snapshot 維持を共用する。成功時に更新日時・収録件数・今回追加した GP 対象曲数と、画像の「新規取得」「既存再利用」の件数を表示する。 | M4 master DB の `generated_at` と直前 DB との差分、完成済み DDR WORLD snapshot の更新日時・取得曲数・画像数。追加件数のない旧 v1 snapshot も読み込む |
| Step 2 ジャケット収集 | `ddr-konaste` 候補を明示選択して `収集開始`。1280×720 プレビュー、`このジャケットを保存`、既定 OFF の自動保存、`収集を停止` を既存経路へ接続する。右側に未収集曲一覧と今回の採用件数を表示する。 | v7 の未収集件数と該当 `songs`、実行中の採用済み observation 数 |
| Step 3 AI 補助レビュー | `未レビュー` に 2 レーンを表示し、`レビュー済み` で現在の結果と訂正下書きを扱う。XLSX と AI 候補取得を独立操作にする。 | 現行 `review_references` の `stored_status` と、観測ごとの人の下書き・AI 補助結果 |
| Step 4 近似 M7 収集 | 左に近似ペアの VS 比較カード、右に選択曲の RESULT 入力と 2 つの ROI を置く。欠落あり／すべてを切り替え、左右の曲を個別に選択する。 | v7 の `near_jacket_inventory` と `result_text_features` |
| Step 5 リリース検証 | 4 条件を一画面に表示し、未達条件から Step 2・3・4 へ戻れるようにする。明示操作で候補生成と整合検証を行い、各コマンドの結果を表示する。 | v7 の `release_readiness` と今回の 3 コマンドの受領結果 |
| Library 全曲カタログ管理 | 現行の GP 対象曲／収集状況／孤立参照のサマリ、曲検索、収集状態と M7 状態の複合フィルタを表示する。曲の登録ジャケット一覧、詳細プレビュー、選択した登録の削除を扱う。 | v6 互換の `coverage`、`songs`、`review_references` と曲別 M7 カバレッジ |

Step 1 は既存の build → inspect → atomic publish の更新サービスと、公式 snapshot の一式 publish を使う。公式一覧の総ページ数が確定するまで取得済みページ数を表示し、正常な空ページを受けてからジャケット取得数を総数とともに表示する。曲情報更新は総数を得られない間、処理段階と不定進捗を表示する。取消は既存の停止境界で完了を待つ。どちらも失敗時は直前の有効な DB／snapshot と日時・カウントを維持する。AC 収録歴の事前確認は [現行マスタ更新手順](../../master/README.md#ac収録歴を含む通常のマスタ更新) に従う。

Step 2 のフォーカス曲は運用上の目印で、採用する observation の曲 ID を設定しない。プレビューはアスペクト比を保持し、採用前のフレームはメモリ内に置く。手動保存、自動保存の明示 opt-in、composite identity による重複抑止、明示停止後の既存自動照合を維持する。自動保存は起動・新規セッション・再開ごとに OFF に戻す。停止後は新しいフレームを取り込まず、処理結果の projection を再読込する。

Library の削除は対象の曲と登録を確認ダイアログに示し、確定時だけ既存の [catalog writer](../../tools/vision_poc/jacket_reference_catalog.py) の `delete_reference` 経路を呼ぶ。対象の登録と関連候補・履歴を既存仕様どおり処理し、元画像・収集 artifact と別登録の M7 result-text feature は保持する。成功後に projection を再読込して残件を更新する。

### WPF

[現行 MainWindow.xaml](../../tools/jacket_catalog_collector/src/JacketCatalogCollector/MainWindow.xaml) は `MinWidth=1040`、`MinHeight=700`（DIP）。実装では作業領域幅 1024 DIP でウィンドウを収められるよう、ウィンドウ枠込みの `MinWidth` を 1024 DIP 以下にする。100% 表示の実機で 1024 幅、Windows の表示倍率が高い環境では実際に利用できる DIP 幅で検証する。

共通の `ResourceDictionary` に背景（`#101822`）、レール（`#131E2C`）、カード（`#192633`）、境界（`#354759`）、本文（`#EDF4FB`）、選択（`#B0A8FF`）と成功・警告・エラーのブラシを定義する。カード、レール項目、ボタン、`DataGrid`、入力欄、フォーカス表示に共有スタイルを使う。モックのゲーム画面とジャケットはサンプル素材の表現であり、WPF の通常 UI は標準コントロールと単色ブラシで構成する。色と状態ラベルを併記する。

左レールは標準 218 DIP、1024 DIP 付近では 194 DIP を目安とし、本文は `Grid` の `*` 列を使用する。ボタン列は `WrapPanel`、曲名は折返し、本文は縦スクロールを許可する。2 列の狭い組ではプレビュー／比較カード／詳細を縦に積める。横スクロールを許容する範囲は幅が必要な表の内部とし、アクションを表の外へ置く。Tab 移動で可視のフォーカスを保ち、確認ダイアログ終了後は呼出元へ戻す。

## 処理状態とデータ境界

起動時検証・再読込から、以下の操作中まで、collector の排他中フラグを共有する。状態を開始時に取得し、後続処理が終わってから解除する。状態表示と閲覧、進行中の操作に属する明示ボタンを残し、同じコマンドの二重実行、他の取得・書込み・XLSX 処理・検証開始を抑止する。

| 処理中の状態 | 受け付ける操作 | 完了・失敗時の反映 |
| --- | --- | --- |
| 曲情報更新／公式取得 | 当該処理の取消 | 完成した一式だけを既存の公開先に切り替える。取消・失敗時は直前の入力を表示し、理由を表示する。 |
| ジャケット収集／停止後照合 | 収集中の明示保存、自動保存切替、停止。停止後照合中は閲覧のみ | 安定した観測だけを既存 ingest で扱う。保持済み観測や失敗時の retry 経路は現行どおり。 |
| AI 評価／XLSX／レビュー反映 | 閲覧のみ | AI・XLSX import は下記の各下書き境界。反映は既存 batch writer の全件 transaction。 |
| RESULT 取得／M7 登録 | 取得中は当該 capture の停止。登録中は閲覧のみ | 入力を検証して ROI をプレビュー。登録の transaction が成功したときだけ入力曲の集計を再取得する。 |
| 候補生成・整合検証 | 閲覧のみ | 入力を保持し、未成功の候補を準備完了と表示しない。 |

明示書込み後の projection 再読込だけが失敗した場合は、書込み失敗として再実行を誘導せず「保存済み・状態の再取得に失敗」と表示する。直前の表示が残る場合は更新前の状態と明示し、再取得が通るまで次の書込み・リリース検証を抑止する。Python の exit code 0 と契約に適合する stdout の両方を必須とし、stderr は別の診断経路で扱う。鍵、source bytes、feature payload は通常ログへ出さない。

## Projection v7

Projection v6 は `master`、`catalog`、`coverage`、`songs`、`review_references` を UTF-8 の単一 JSON で返す契約だった。[Python producer](../../tools/vision_poc/jacket_catalog_review_projection.py) と [C# モデル](../../tools/jacket_catalog_collector/src/JacketCatalogCollector/ProjectionModels.cs)・[loader](../../tools/jacket_catalog_collector/src/JacketCatalogCollector/ProjectionService.cs) は子 4 で v7 へ切り替えた。

v7 はこの 5 フィールドの順序以外の構造・型・null 許容・意味をすべて維持し、`projection_schema_version` の整数値を `7` に変え、下記の 3 フィールドを必須で追加する。例は追加部分とバージョンのみを示す。v7 producer と C# loader は同時に切り替え、旧バージョンと混在させない。既存 fingerprint の master/catalog 生成前後検査は追加処理まで含める。M5b jacket reference catalog の schema version は 1 のままとする。

```json
{
  "projection_schema_version": 7,
  "result_text_features": {
    "songs": [
      {"song_id":"song-a","title_count":1,"artist_count":1,"status":"complete"},
      {"song_id":"song-b","title_count":1,"artist_count":0,"status":"missing artist"}
    ]
  },
  "near_jacket_inventory": {
    "status":"available",
    "reason":null,
    "threshold":0.12,
    "pair_count":1,
    "song_count":2,
    "incomplete_song_count":1,
    "pairs":[
      {
        "rank":1,
        "song_id_a":"song-a",
        "song_id_b":"song-b",
        "reference_id_a":"reference-a",
        "reference_id_b":"reference-b",
        "distance":0.042681,
        "risk_band":"A",
        "common_chart_signatures":[{"play_style":"single","difficulty":"expert","level":15}],
        "feature_status_a":"complete",
        "feature_status_b":"missing artist",
        "collection_required":true
      }
    ]
  },
  "release_readiness": {
    "uncollected":{"count":0,"status":"passed"},
    "unreviewed":{"count":0,"status":"passed"},
    "near_m7_missing":{"count":1,"status":"blocked"},
    "bind_release_pair":{"status":"not_run"},
    "status":"blocked"
  }
}
```

### 曲別カバレッジと近似ペア

- `result_text_features.songs` は v6 の `songs` と同じ GP 対象 `song_id` を 1 曲 1 行、ID 昇順で返す。現行 `load_m7_result_text_feature_entries` の `field_name=title` と `artist` の戻り値を集計する。`title_count`／`artist_count` は有効な feature row 数の非負整数で、複数版を含む。`historical master-compatible feature` は current GP song ID と canonical title/artist が一致する場合に含める。古い版の identity drift は除外する。現行版の不整合は projection エラーとする。
- `status` とペアの `feature_status_a/b` は同じ文字列集合を使う。両 field が 0 なら `missing title/artist`、title が 0 なら `missing title`、artist が 0 なら `missing artist`、どちらも 1 以上なら `complete`。artist の canonical 文字列が空の場合も、このカバレッジは画像 feature の有無で決まる。
- [near_jacket_inventory.py](../../tools/vision_poc/near_jacket_inventory.py) の比較を共有する。現行 extractor の `auto_confirmed`／`manual_confirmed` GRID ジャケットを現在の GP 対象 ID へ対応づける。GP 対象外・見つからない曲に紐づく登録は除外する。有効な共通 `(play_style, difficulty, level)` を 1 つ以上持つ異なる曲の組で、全対象登録間の最小距離が `0.12` 以下なら採用する。元の非丸め距離で採用と `A ≤ 0.05`、`B ≤ 0.10`、`C ≤ 0.11`、`D ≤ 0.12` を判定し、返却する `distance` は小数 6 桁に丸める。
- `song_id_a < song_id_b` とする。距離を決めた両側の `reference_id` を返し、同値なら `(reference_id_a, reference_id_b)` の辞書順で決める。プレビューは対応する既存 `review_references.source_image_path` と既存の crop 方法を使い、参照画像が利用不能でもカードは表示する。譜面 signature は DB の文字列と整数 `level` をそのまま使い、重複を除いて tuple 昇順。ペアは現行 inventory と同じ丸め後の距離・canonical title A/B・ID A/B の昇順で並べ、1 始まりの整数 `rank` を振る。
- `collection_required` はどちらかに欠落がある場合の boolean。ペア件数は `pairs.length`、曲件数は全ペアの重複なし ID 数、欠落数はその ID 集合の `complete` 以外の数。共通曲を複数回数えない。利用可能時は `status=available`、`reason=null`、各件数は非負整数。確定登録が 0 件の有効な catalog は collector projection に限り利用可能な空一覧として表現する。
- 現行 inventory は bound metadata を要求し、確定登録 0 件も例外にする。子 4 では projection から利用する共通読込に collector source 専用の `allow_unbound_master=True` を渡し、既存の単体 CLI の既定値と失敗条件を維持する。M7 カバレッジ reader の同じ境界にもこの指定を通す。確定ジャケットの extractor 非対応またはデコード不正で棚卸しだけが失敗した場合は `status=unavailable`、`reason=unsupported_confirmed_extractor` または `invalid_confirmed_feature`、件数 3 項目は `null`、`pairs=[]` とする。その他の DB、schema、fingerprint 失敗は既存の projection 全体のエラーとして扱う。

### 4 条件ゲート

| JSON キー | 合格条件と算出元 |
| --- | --- |
| `uncollected` | `songs.coverage_status == "uncollected"` の曲が 0。未確定観測は別ゲートで数える。 |
| `unreviewed` | `review_references.stored_status` が `needs_review` または `unresolved` の登録が 0。保留・AI 候補・保存だけした下書きは未反映のまま。 |
| `near_m7_missing` | 棚卸しの `incomplete_song_count == 0`。棚卸しが利用不能なら `count=null`、`status=unavailable`。 |
| `bind_release_pair` | 現在の入力に対する 3 コマンドすべての成功を Step 5 が受領したときに合格。read-only projection は常に `status=not_run`。 |

件数のある 3 条件の `status` は `passed`（0）、`blocked`（正）、または上表の `unavailable`。projection 全体の `release_readiness.status` は最初の 3 条件がすべて `passed` なら `ready_to_validate`、それ以外は `blocked`。C# は v7 の必須型、status 語彙、既存 ID・件数との参照整合を検証する。Step 5 の UI は第 4 条件を当該試行の `not_run`／`running`／`passed`／`failed` で表示する。これはセッション中の実行結果で、projection の読込時に復元しない。

## AI 候補下書き補助（子 3）

### 評価の入力とレーン振り分け

[子 1 の PoC](../../tools/decisions_poc/README.md) と [PR #313 の手動実測](https://github.com/tts1374/ddrgp_scorelog/pull/313) では、候補プール GP 対象 100 曲と `NONE_OF_THE_ABOVE` で 40/40 件完走した。正解を含むケースの Top-1 は 30/30、正解を除いたケースの誤同定は 0/10。初期しきい値は `choice >= 0.95`、`margin >= 0.80`、`noul >= 0.80`。通過は正解入りの 24/30（80%）、全体で 24/40（60%）、誤同定 0 件、概算 $0.0377（約 $0.038）。PoC は既知の正解で候補プールを作った評価であり、子 3 では未知観測に対する候補プールで誤同定件数とカバー率を再計測する。

1. 開発者の `AI 候補を取得` 押下時にだけ `gemini-decision-1` を呼ぶ。起動プロセスの `GEMINI_API_KEY` を子プロセスの環境から参照し、空白のみも未設定とする。未設定時は取得ボタンを無効にし、環境変数設定案内を表示する。手動検索・XLSX・レビュー反映は利用できる。秘密値の UI 入力欄、アプリ設定、ファイル保存、コマンド引数、ログ出力を設けない。
2. 現行の未レビュー行を対象とし、既存の artifact 検証で current identity、observation、画像 hash を確認できた行だけについて、曲名／アーティストの song-select ROI、jacket crop、候補の ID／canonical title／artist を送る。送信操作の近くに、送信内容と Gemini Decisions API の宛先を明示する。フル画面、正解ラベル、下書き、確定履歴を送信しない。
3. 候補は current GP 対象曲から、`candidate_evaluation.candidates` と `review_references.candidates` の順にマージし、各集合を ID 昇順、重複を先着優先で除いて先頭 100 曲まで。マージ結果が空の場合だけ、current projection の `songs` から `coverage_status == "uncollected"` の曲を補完する。空文字列・空白のみの ID と重複を除き、`song_id` の Ordinal 昇順（Song Identity Registry の ID ではコードポイント昇順と同じ）で先頭 100 曲まで採用する。補完後も空なら API を呼ばず、`unavailable` / `no_candidates` としてレーン B に表示する。候補があれば `NONE_OF_THE_ABOVE` を最後に追加する。
4. PoC の `choice`／`noul` の応答検証を再利用する。`choice` は候補曲の Top-1 確率、`margin` は Top-1 − Top-2（`NONE_OF_THE_ABOVE` も含む）、`noul` は候補曲に対する Yes の確率。曲候補が勝ったときだけ同じ画像で `noul` を問い合わせる。丸める前の値で比較し、すべてを満たす行だけレーン A に置く。その他の行はレーン B に置き、拡大 ROI、上位候補、手動検索、却下を提供する。欠落、不正な応答、API 失敗をゲート通過に変換しない。診断は安全な失敗分類と取得できた HTTP status までにする。

### ローカル補助 JSON

`data/jacket_catalog_collector/ai-review-suggestions.v1.json` は現時点の参考候補だけを保存する。UTF-8 の単一 JSON とし、既存 draft store と同様に同じディレクトリへ一時書込みして atomic に置き換える。終了した評価で実際に処理した行だけを更新し、未処理の同一入力世代の行は保持する。評価が処理開始前に失敗した場合は既存ファイルを保持する。未知版・不正な文書は参考候補を表示せず、理由を通知して手動作業と次の明示評価を許可する。

```json
{
  "schema_version":1,
  "model":"gemini-decision-1",
  "master_version":"master-version",
  "master_source_hash":"<master.source_hash>",
  "catalog_identity":"ddrgp-local-jacket-reference-catalog",
  "catalog_created_at":"<catalog.created_at>",
  "rows":[
    {
      "observation_id":"observation-a",
      "reference_id":"reference-a",
      "revision":0,
      "status":"gate_passed",
      "reason":null,
      "choice":[{"option_id":"song-a","probability":0.98},{"option_id":"NONE_OF_THE_ABOVE","probability":0.02}],
      "margin":0.96,
      "noul":0.92
    }
  ]
}
```

文書の identity 文字列は projection と完全一致を要求する。行は `observation_id` ごとに一意。現行の未レビュー `reference_id`／observation ID／非負整数 `revision` と一致した行だけを表示する。ID、model、status は空でない文字列。`choice` は確率降順、同値なら ID 昇順の上位 2 件（有効な応答なしなら空配列）。値は有限な 0〜1。`margin`、`noul` は取得して検証できた場合だけ数値、それ以外は null。候補以外を勝者とする応答も配列には保持し、曲の選択肢にはしない。状態と `reason` は、`gate_passed`／null、`hold`／`threshold_not_met` または `none_of_the_above`、`unavailable`／`input_unverified` または `no_candidates`、`error`／`api_error` または `invalid_response`。再読込時も現在の候補曲 ID としきい値条件を照合する。元画像、応答の生データ、鍵は含めない。

### 手動下書きと反映

- [ManualReviewDrafts.cs](../../tools/jacket_catalog_collector/src/JacketCatalogCollector/ManualReviewDrafts.cs) の `data/jacket_catalog_collector/manual-review-drafts.v1.json` は維持する。`draft_schema_version=1` と `drafts` を持ち、行は `observation_id`、`status`、nullable `truth_song_id`、非 null `notes` のみ。未レビューは `unreviewed`／`confirmed`／`rejected`／`hold`、レビュー済み訂正は `unchanged`／`confirmed`／`rejected`／`hold`。確定には current song ID が必要、却下の song ID は null。
- AI 評価・補助 JSON の読込は、下書きファイルとメモリ内の手動編集値を一切更新しない。保存済み下書き、保存前に編集された行、XLSX 取込み済み下書きは、人の編集が優先。手動編集済みの観測はレーン A の AI 一括候補から外し、既存の未反映下書きとして Step 3 から開いて編集・反映できる。補助候補は参照表示に限る。
- レーン A のチェックは初期未選択。編集・除外できる。現在のレーン A で開発者が編集した曲選択は、今回の確認対象に含められる。対象と曲名を確認した後の `一括反映` 確認でだけ選択を `confirmed` の手動下書きへ移す。レーン B の候補クリック・手動検索は選択を下書きへ移し、却下は `rejected` の明示選択とする。どちらも DB 反映は明示操作の後に既存 batch writer を使う。反映直前に下書きと projection の revision/current status/song/notes を照合し、競合・不正があれば全件 rollback し、下書きを保持する。成功後は反映した行の下書きだけを削除する。
- 既存 XLSX export は検証済み ROI を埋め込んだ `Manual Review`／`Master Songs`／`Metadata` を扱い、import は現行の `m5c-manual-review-xlsx-v1` を全件検証してから手動下書きへ反映する。AI 未設定状態でも利用できる。UI は import と DB 反映を別操作にする。

## M7 result-text feature 収集・登録（子 4）

1. 選択した近似ペアの片側の GP 対象曲と canonical title/artist、現時点の欠落状態を表示する。ライブでは既存 WPF window capture の対象候補から `ddr-konaste` を手動選択し、クライアント領域 1280×720 を検査する。`RESULT 画面を取り込む` で確定済み RESULT のフレームを 1 枚だけメモリに保持する。ウィンドウの終了、リサイズ、切断、取消時は入力候補を破棄する。
2. PNG では標準の開くダイアログで 1 枚を明示選択する。実ファイル形式が PNG、単一フレーム、デコード可能、1280×720 であることを確かめる。拡張子だけで判定せず、画像の補正、リサイズ、範囲外 crop、素材の複製を行わない。どちらも [既存 PoC](../../tools/vision_poc/runner.py) の RESULT ヘッダー・詳細パネル・シングル／デュアルレイアウト判定を使い、確定 RESULT の表示であることを開発者がプレビューで確認する。判定できない入力は登録不可。PoC のラベル付き fixture 名による countup 除外は実入力の判定に使用しない。
3. `m7-result-title-artist-roi-v1` は左上原点の `(x, y, width, height)` で `song_title=(488,274,304,32)`、`artist=(548,306,184,26)`。元画像と両方の crop を表示する。既存 `extract_title_image_feature`／`extract_artist_image_feature`、`result_text_feature_record` を使う。画像 feature で曲 ID を推定せず、開発者が表示内容と選択した曲の一致を確認する。入力モード・曲の変更でプレビュー・登録対象を破棄し、取得失敗後は以前の入力を再利用しない。
4. 明示登録時だけ、Python 側から [既存 writer](../../tools/vision_poc/jacket_reference_catalog.py) の `store_m7_result_text_feature_rows` に accepted の 1 行を渡す。行は `feature_status="accepted"`、選択した `song_id`、current canonical `title`／`artist`、`organized_file`、`title_feature`、`artist_feature` を持つ。`organized_file` には `live/<image-sha256>.png` または `local/<image-sha256>.png` の論理名を用いる。writer は current GP ID と canonical、master drift、feature version と ROI version、payload と hash を検査し、両 field を 1 回の `BEGIN IMMEDIATE` 内で処理する。試行前に選んだ master version/source hash を CLI へ渡し、transaction 内の current identity が変化した場合は拒否する。
5. 冪等再実行は既存の feature ID または `song_id/field_name/feature_version/feature_hash` の unique 制約に収束する。現行 writer の `INSERT OR IGNORE` では衝突も duplicate となるため、子 4 では同 transaction 内で対象行の ROI、canonical と payload が同じ場合だけ duplicate とし、異なる場合は rollback する。historical master-compatible な同一 payload は既存 provenance を保持する。collector source の unbound metadata を許容する場合は既存 writer へ用途を明示する引数を渡し、従来の既定値は維持する。`import-result-text-features` は既存の bound catalog → collector source の移送経路であり、画像入力の登録には呼ばない。
6. 成功時は `inserted_feature_count`／`duplicate_feature_count` と projection の更新結果を表示する。両 field が有効になった曲だけ欠落件数から外す。入力失敗、transaction 例外、identity drift 時は理由を表示し、既存の feature と収集 artifact を保持する。SQLite を WPF から直接操作しない。

登録の subprocess 境界では、WPF がプレビュー済みの 1 枚を PNG bytes として binary stdin に書き、EOF で閉じる。添える値は固定 master/catalog path、選択した `song_id`、プレビュー時の master version/source hash、入力種別 `live`／`local`。ファイルパスを渡して再読込する経路を設けず、Python は受け取った同一画像を再検証・crop・feature 化して writer を呼ぶ。標準出力は既存 writer の receipt を UTF-8 の単一 JSON で返す。次の projection が `complete` を確認してからリリース前提の残件表示を更新する。

## bind-master / release-pair 実行契約（子 5）

3 前提が既知かつすべて 0 のときのみ `候補を生成して検証` を有効にする。未達は件数と戻り先、集計不能は理由を表示する。開始直前に同じ projection を再取得し、開始時点の件数と identity を確認してから排他を確立する。起動カレントディレクトリはリポジトリ直下、すべて同じ M4 master DB パスを使い、実行には次の既存 CLI と引数を使う。

```powershell
python -X utf8 -m tools.vision_poc.jacket_reference_catalog validate-bind-inputs --source-catalog databases/jacket-catalog.sqlite --master-db databases/ddrgp-master.sqlite
python -X utf8 -m tools.vision_poc.jacket_reference_catalog bind-master --source-catalog databases/jacket-catalog.sqlite --output-catalog databases/jacket-catalog-release.next.sqlite --master-db databases/ddrgp-master.sqlite
python -X utf8 -m tools.vision_poc.jacket_reference_catalog release-pair --catalog databases/jacket-catalog-release.next.sqlite --master-db databases/ddrgp-master.sqlite
```

- 既定候補は `databases/jacket-catalog-release.next.sqlite`。既に存在する場合は最小の未作成番号で `jacket-catalog-release.next-2.sqlite` 以降を同じディレクトリで選び、選んだ出力先を実行前に表示する。既存 CLI の path 制約に合わせ、`databases/` 直下の新規 SQLite ファイルだけを用いる。元カタログと現在使用中の候補を保持する。既存ファイルとの衝突は再試行で別の候補名を選ぶ。
- `validate-bind-inputs` は source を read-only 検証し、`source_catalog`、`catalog_schema_version`、`source_master_version`、`target_master_version` を返す。target は起動時検証の master version と照合する。source の版が空／旧版でも既存 CLI の条件を維持する。
- `bind-master` は source の read-only backup を使い、新しい catalog を current master に bind する。`source_catalog`、`output_catalog`、`catalog_schema_version`、`master_version`、`preserved_result_text_feature_count` を検査する。source と output が別で、出力が選んだ path に一致し、版が preflight と一致することを確認する。現行 writer は自段階の失敗時にその段階で作成した出力を掃除する。
- `release-pair` は同じ候補と master を read-only 検証し、`catalog_identity`、`catalog_schema_version`、`catalog_master_version`、`master_version` を返す。identity・schema を expected 値と照合し、両 master version が preflight と等しいときだけ完了。既存 CLI は metadata の整合を担い、収集件数は projection の前提ゲートが担う。
- 各段階のログにはコマンド名、実行状態、終了コード、確認した version／出力先、失敗理由を表示する。非 0 終了、不正な JSON、値や出力先の不一致はその段階で停止し、後続を待機のままにする。bind が成功し後続段階だけ失敗した候補は「未検証」と表示して保持し、再試行は新規パスを選ぶ。最終段階成功後に入力を再検証し、projection の前提件数と master/catalog fingerprint に変化がなければ第 4 条件を `passed` とする。外部変更または collector での次回入力更新・レビュー・削除・登録で結果を失効させ、次の検証を要求する。

準備完了で表示する成果物は、検証した候補カタログのパスと M4 master DB の版。公開 `DDRGpScoreViewer`、installer、Release build、通常監視の `RESULT同定根拠` はこの導線の対象外。GitHub Release 公開・本番 Web デプロイ・既存プロセスへの候補切替は従来の別手順で扱う。

## 子 Issue の分割と完了条件案

依存順は子 3 → 子 4 → 子 5。子 3 は Step 3 を v6 で実装し、子 4 が v7 producer/consumer と 4 条件の読取りサマリを同時に導入する。子 5 は v7 の前提ゲートを使い、明示実行の成否を Step 5 に接続する。

| 子 Issue | 実装境界 | 完了条件案 |
| --- | --- | --- |
| 子 3 | 共通 WPF シェルと既存 Step 1／2／Library の配置、Step 3 の 2 レーン、AI 評価・補助 JSON・既存下書きへの接続 | 環境変数未設定で API 取得を抑止し、手動・XLSX が動く。しきい値境界、候補なし・API 失敗、保存済み／編集中の下書き保護、明示反映と競合時 rollback を確認。未知観測で初期ゲートを測定する。 |
| 子 4 | Python と C# の v7 切替、近似ペアと Library の M7 カバレッジ列、Step 4 の入力・writer 接続 | リスク帯境界、共通譜面、同じ曲の重複排除、空一覧・不正登録、historical master-compatible feature を fixture で確認。ライブ／PNG の両経路、拒否入力、再登録の冪等性と rollback、登録後の projection／残件更新を確認する。 |
| 子 5 | Step 5 の 4 条件、実行結果、既存 CLI 呼出しと候補の扱い | 前提ゲート未達時の抑止、各段階の失敗停止、既存出力衝突時の新規名、3 段階成功後の状態、入力変更による失効を確認。fixture で元カタログの書込みなしと既存候補保持を検証する。 |

既存の WPF・Python・Web、SQLite schema、履歴資料は #314 の成果物に含めない。
