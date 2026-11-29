# Web Player Data設計

Issue #205で実装する、公開Player Dataページとread-only Public API V1の正本です。Player identityは[`11_web_player_identity.md`](11_web_player_identity.md)、公開Best集合は[`12_web_best_sync.md`](12_web_best_sync.md)を参照します。

#213の未実装の[マイプロフィール](15_web_my_profile.md)はGoogleログイン必須の管理画面である。本設計の公開ページ・Public APIは認証不要のまま維持する。後続の公開集合は[Web自己歴代Best](16_web_historical_best.md)として過去PCのBestも保持し、現在PCのDBとの一致を要求しない。既存Public APIのfield・集計・閲覧契約は維持する。

## 責務境界

- Cloudflare上のIdentity、Web Best同期、公開Player Dataは同一Worker、同一D1、same-originで提供する。
- 公開URLは`/player/{public_player_id}`とし、Viewer認証を要求しない。内部`player_id`とApp CredentialはHTML、URL、Public APIへ出さない。
- Playerが存在しない場合はWorkerからHTTP 404を返す。Playerが存在し公開Bestが0件の場合はHTTP 200のempty stateを返す。
- 公開データはread-onlyで、D1の`player_chart_bests`とshared masterから導出する。

## Public API V1

| Method | Route | 責務 |
|---|---|---|
| `GET` | `/api/v1/public/players/{public_player_id}` | display name、`public_bests_updated_at`、style別Best・Level・Flare Skill summary |
| `GET` | `/api/v1/public/players/{public_player_id}/bests` | Level / Version / Title探索、stable sort、keyset cursor pagination |
| `GET` | `/api/v1/public/players/{public_player_id}/flare-skill?style=SP\|DP` | 公開Best由来のカテゴリTop30、カテゴリ合計、TOTAL、rank |

Public APIは認証不要だがsame-origin UI用とし、wildcard CORSを付与しない。responseは`Cache-Control: no-store`とする。不正queryは`INVALID_QUERY`、不正cursorは`INVALID_CURSOR`、Player不在は`PLAYER_NOT_FOUND`の既存error envelopeで返す。

プレイスタイル別の `styles[style]` には、`published_best_count` と同じ公開譜面集合で通常スコア990,000点以上の `aaa_count`、CLEARがMFC / PFC / GFC / FCの `fc_plus_count` を返す。収録終了譜面に残る公開記録も含み、該当記録がなければ0とする。

`styles[style].levels[]` は現行譜面の `active_chart_count` と `active_published_best_count` に加え、公開記録を以下の区分で数える。Player APIとHTML bootstrapは同じ集計を返す。

| 項目 | 内訳 |
| --- | --- |
| `rank_counts` | `aaa`（990,000点以上）、`aa_plus`（950,000〜989,999点）、`aa`（890,000〜949,999点）、`a`（790,000〜889,999点）、`b_or_below`（790,000点未満） |
| `clear_counts` | `mfc`、`pfc`、`gfc`、`fc`（FC / FULL COMBO）、`clear`、`failed` |
| `flare_counts` | `ex`、`ix`、`viii`、`vii`、`i_to_vi`（I〜VI） |

`rank_counts` と `clear_counts` の合計はそれぞれ `active_published_best_count` と一致する。`flare_counts` の合計は `active_published_best_count` 以下で、`active_published_best_count` は `active_chart_count` 以下となる。

## Best表示集合

一覧の基本集合は、選択styleの現行chartと、収録終了後もPlayer Bestが残るchartである。現行chartはBestがなくても`best: null`として返す。収録終了かつBestなしのchartは返さない。Level / Version summaryの母数は現行chartだけを使う。

公開記録がない場合はSCORE / RANK、EX SCORE、CLEAR、FLAREの各欄に`—`を1つ表示する。記録の欠如は未プレーを意味しない。

RANKはD1へ保存せず、Desktopと同じscore境界からWorkerで導出する。SCORE、EX SCORE、CLEAR、FLAREは譜面ごとの独立Bestであり、1回のRESULTを表さない。

自己ベスト一覧の先頭列の見出しは「曲名」とする。スコアは本文色の等幅数字で表示し、RANKを横に添える。CLEARは中立色のピルと成績色のランプを使い、`FULL COMBO`を`FC`と表示する。自己ベストとフレアスキルの各一覧で同じFLARE値には同じ配色を使う。

探索方法はレベル、バージョン、曲名の3種類とする。空の曲名検索では「全譜面」を表示する。初期sortはSCORE高い順で、記録なしは末尾に置く。URLから復元した未知のバージョンも選択肢に含め、結果欄・内部状態・API検索条件を一致させる。

URLで `mode` を省略した場合と未知の値を指定した場合は `mode=level` とする。初期Lvは選択中のプレイスタイルで公開自己ベストがある現行譜面の最大Lvをbootstrapから選び、該当譜面がなければLv.1とする。有効なURLのLv、手動選択、履歴から復元したLvを優先し、ページ内ではSP / DPごとに選択Lvを保持する。

レベル探索では公開記録数を表示し、バー直上のタブで達成内訳を切り替える。初期表示はRANKとし、タブの選択はページ内の状態として、レベルやプレイスタイルを変えたときも保持する。タブの選択に伴うURL・履歴・ブラウザー保存領域への書き込みは行わない。

- RANKは AAA / AA+ / AA〜AA- / A+〜A- / B+〜D / 未記録。
- CLEARは MFC / PFC / GFC / FC / CLEAR / FAILED / 未記録。
- FLAREは EX / IX / VIII / VII / I〜VI / 未取得。

未記録は現行譜面数から公開記録数を引いた値。未取得は現行譜面数からFLAREを取得した譜面数を引いた値で、公開記録のない譜面と、公開記録にFLAREがない譜面を含む。

一覧で譜面を展開すると、曲名全文、アーティスト、初出バージョン、収録終了の情報とフレアスキル枠・算出ポイントを確認できる。`/bests` の各譜面は曲の `flare_category`（`CLASSIC` / `WHITE` / `GOLD` / `null`）を返す。`null` は対象外として表示し、フィールド自体が省略された場合は初出バージョンから補う。算出ポイントを表示するのは、カテゴリ対象の現行譜面に公開FLAREがある場合とする。

sortは固定enumからD1の`ORDER BY`とcursor条件へ対応付け、title、difficulty固定順、`chart_id`までをsecondary keyにする。D1は`limit + 1`件だけ返し、次ページ判定に使う。score / EX SCORE sortでは`best: null`を常に末尾へ置く。cursorはversion、query scope、sort、最終rowの比較keyをbase64urlで表現し、frontendはopaque値として扱う。

Title部分一致はcanonical titleと検索用別名を対象とする。master DBの`song_aliases`にある曲名表記と、確認済みの`master/title_search_aliases.json`を別名として使う。検索語・canonical title・別名には、同じ小文字化、Unicode NFD分解、Latin文字のアクセント除去、`æ → ae`・`ø → o`変換、NFC再合成を適用する。日本語の濁点と記号は保持する。D1では`title_search_key`または`song_title_search_aliases`に`instr`で一致するsongを絞ってからkeyset paginationし、別名が複数一致してもchartを重複させない。Desktopの「曲名から」も同じ検索語・別名集合を使い、表示用titleとsort順は変えない。

## Flare Skill

Workerは現行・非removed chartの`best_flare_rank`、level、play styleと共有マスタの曲別`flare_category`を使う。GP表示用versionは維持し、現在GPでプレー可能な過去AC曲を含むGP用集計とする。確認済みAC収録歴なし・未解決・GP対象外のカテゴリNULLは正常な除外とする。Lv1〜19 × FLARE I〜EX完成値、CLASSIC / WHITE / GOLD分類、カテゴリTop30、tie-break、TOTAL rank閾値はDesktop #198と同じgolden fixtureで検証する。SP / DPは分離し、対象0件はTOTAL 0、rank NONEとして返す。

合計と次のランクまでの残りポイントを表示し、現在の閾値から次の閾値までの進捗を示す。最高ランクは到達済みと表示する。各カテゴリは初期状態で上位10件（10件以下なら全対象）を表示し、30件に達したカテゴリには30位のポイントを表示する。10件を超えるカテゴリは「全N件を見る」と「折りたたむ」で独立して開閉できる。Nは実際の対象件数で最大30件。展開前後で順位・並び順・カテゴリ合計・TOTALを維持する。

## HTML bootstrapとrouting

`/player/*`はStatic Assetsより先にWorkerを実行する。Player存在時はStatic AssetsのSPA shellへ次を注入する。

- Player固有のtitle、description、OGP、queryなしcanonical URL
- `noindex,follow`
- Public Player APIと同じDTOのbootstrap JSON

bootstrap JSONは`<`、`>`、`&`、U+2028、U+2029をescapeし、requestごとのnonceを付けた`application/json` scriptへ格納する。プレイヤーバナーには公開名、`SINGLE` / `DOUBLE` の切替、`最終更新`、`URLをコピー`、フレアスキルの集計、公開譜面数と `AAA` / `FC+` の件数を表示する。自己ベストとフレアスキルの一覧は表示中のビューに応じてPublic APIから取得する。全プレイスタイルで公開記録が0件ならバナーと空状態を表示し、一覧取得を省く。

Worker生成HTMLはstrict CSP、`nosniff`、`no-referrer`、frame拒否、Permissions Policy、`Cache-Control: no-store`を明示する。CSPはselfとrequest nonceだけを許可し、`unsafe-inline`、`unsafe-eval`、外部CDNを必要としない。Viteが挿入するscript・style用nonce placeholderをWorkerでrequest nonceへ置換し、開発時のReact起動scriptと動的styleも同じnonceで許可する。

## URL stateとresponsive表示

pathはPlayer identity、queryは`style`、`view`、`mode`、`level`、`version`、`q`、`sort`を扱う。初期ビューは自己ベストで、省略、`view=best`、旧URLの`view=overview`を同じビューへ復元する。共有URLでは自己ベストの`view`を省略し、フレアスキルは`view=flare`を付ける。検索語は空でないとき、sortは既定値と異なるときに付ける。pagination cursorは共有URLへ含めない。自己ベストとフレアスキルはloading / empty / API errorを独立状態として扱う。

最上位タブ、SINGLE / DOUBLE、探索方法、レベル・バージョン・sortの選択変更を履歴に追加し、ブラウザの戻る・進むで条件と対応するデータを復元する。探索条件は別の最上位タブでもqueryに保持する。検索文字の入力は現在の履歴項目とURLを置換し、文字ごとの履歴は増やさない。同じ値の再選択と履歴復元では履歴を追加しない。

Bestの追加取得失敗は一覧の後ろに表示し、既存行と件数・選択条件を保持する。再試行は同じcursorの追加ページを取得し、成功時だけ一度追加する。条件変更時は追加取得の失敗状態を破棄し、古い条件の応答を新しい一覧へ混ぜない。

公開ページの「GP Score Log」ロゴはTOP `/`へ移動する。右上の「マイページ」から`/my/profile`へ進み、フッターからGitHubを開ける。フッターの「利用ガイド」では公開記録と集計の見方を確認できる。[Web 公開ページの見方](../user-guide.md)

900pxを超える幅では自己ベストを探索レールと成績表の2ペインに配置し、フレアスキルのカテゴリは3列に並べる。900px以下は縦積みとする。680px以下はレベル・バージョンの候補をセレクトに切り替え、自己ベストを専用カードで表示する。フレアスキルはモバイルで表示カテゴリを切り替えられる。1280 / 768 / 390pxのライト・ダーク表示で、長い曲名や詳細を横スクロールせず読めるようにする。

## 採用した視覚基準

公開プレイヤーページのレイアウトと配色は、Issue #296 の設計資料を参照する。[Web 正本モック](../wireframe/web-mock.html)、[デザインシステム](../wireframe/design-system.md)

トップ、公開プレイヤーページ、マイプロフィール、App連携確認、公開記録削除、アカウント削除、ログイン失敗、Worker生成404で、CSSの`prefers-color-scheme`により閲覧端末・ブラウザーの明暗へ初期表示から自動追従する。表示中の変更にも追従し、情報がない環境はライト。テーマは端末設定だけを参照し、Appの保存設定とは独立する。共通の色は`public/theme.css`を利用し、同じoriginのCSS配信と既存CSPを維持する。

進捗は `<progress>`、フレアスキルカテゴリ別内訳とレベル別達成状況の積み上げ表示はSVGの矩形で描画する。

## Migrationとdeploy

Public browse用migrationは既存tableへのindex・`title_search_key`追加と、検索用別名table追加で、旧Workerへ先に適用できる。既存songの検索keyはmigrationで補完し、以後のmaster exportがtitleと検索用別名を更新する。productionは`ddrgp-scorelog` Workerと既存D1を使用し、`PUBLIC_WEB_ORIGIN`とWindows appの既定API originは`https://ddrgp-scorelog.tts1374.workers.dev`に揃える。Windows appの公開ページ導線も同じoriginの`/player/{public_player_id}`を開く。

main更新時のdeploy workflowはWeb検証、master parser・identity registry test、同じcheckoutのregistryによるmaster生成・検査を実行する。D1 SQLは同じcheckoutのexporterと検索用別名から生成し、D1 migration、shared master SQL投入、Worker + Static Assets deployの順に進む。master sourceと検索用別名の変更も起動対象とし、master生成・検査・投入に失敗した場合はdeployを停止する。未登録の新曲・新表記は既存IDとの対応を確認してregistryへ追加する。初回公開前に新Workerへ既存productionと同じsecretを設定し、旧endpointを使う配布版のサポート期間中は旧WorkerのAPIを維持する。

開発環境のWindows appは既定で`https://ddrgp-scorelog-dev.tts1374.workers.dev/`へ登録・同期し、公開ページ導線も同じdev Worker originを使用する。local Webは画面・API検証用として、`DDRGP_WEB_API_ORIGIN=http://127.0.0.1:5173/`で明示選択できる。Google実認証は14/15の固定HTTPS callbackを使用し、local HTTPで登録・引き継ぎを完結させない。`npm run dev`は開発用secretを`.dev.vars`へ保持し、`.wrangler/development`配下のlocal D1へmigrationとlocal masterのexportを適用してからViteを起動する。本番D1、browser E2Eのlocal D1、Windows側の本番identity・同期状態とは保存先を分離する。
