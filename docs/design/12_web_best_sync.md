# Web Best同期設計

Issue #204のPlayer Best同期の初期設計記録です。初期decisionは[`ADR 0007`](../adr/0007-local-source-of-truth-and-stable-web-best-replica.md)を参照します。#213の現在契約は[`14_google_player_recovery.md`](14_google_player_recovery.md)、[`16_web_historical_best.md`](16_web_historical_best.md)、[`ADR 0012`](../adr/0012-purpose-bound-google-identity-confirmation.md)を正本とします。本書のbatch、通常full snapshot、設定保存による登録・名前編集およびstatement数は#204時点の記録です。現在の通常同期は追加・改善mergeで、snapshotは本人が内容を確認した明示置換に使用します。

## 責務境界

- 正式個人スコアDBがPlayer scoreのSource of Truthで、D1は公開用replicaである。
- 同期はLocalからWebへの一方向である。WebからLocal scoreを編集しない。
- Web失敗、停止、認証失敗は正式保存を失敗扱いにしない。
- Web Bestの母集団は`source_captures.source_kind = 'capture'`の正式保存playだけである。`manual`、`manifest`、`timestamped`と未知のsource kindは集計前に除外する。
- Recent play、全履歴、master metadata、capture・画像認識・診断情報は同期しない。

## PlayerChartBestProjectionV1

譜面ごとに次の5 fieldだけを公開する。

| field | 集計契約 |
|---|---|
| `chart_id` | M4 masterとWeb shared masterで共通の永続ID |
| `best_score` | capture由来playのscore最大値 |
| `best_ex_score` | capture由来playのEX SCORE最大値。`best_score`と別play由来でよい |
| `best_clear_type` | `MFC > PFC > GFC > FC > CLEAR > FAILED`。Localの`FULL COMBO`は`FC`へ正規化 |
| `best_flare_rank` | `clear_type != FAILED`のplayだけを対象に`EX > IX > VIII > VII > VI > V > IV > III > II > I`。実績なしは`null` |

field順を固定したcanonical JSONのSHA-256をProjection hashとする。title、artist、level、difficulty等はD1 shared masterから解決し、clientから送信しない。

## Local同期状態

`data/web-sync/web-best-sync.sqlite`は正式個人スコアDBと分離したapp-owned stateで、同期ON/OFF、full snapshot要求、status、最終成功時刻、retry情報、譜面ごとのdesired hash・synced hash・deferred errorを保持する。desiredだけがある状態はpending upsert、syncedだけがある状態はpending delete、両hashが一致する状態はsyncedを表す。

開発環境では`data/web-sync/development/web-best-sync.sqlite`を使用する。従来の本番originに紐付いた状態fileは保持し、開発用へ読み込まない。開発用の初期状態は同期OFFで、同じ開発接続先のidentityと組み合わせて使用する。

capture由来playの正式保存成功後に対象を含む現在Projection集合を再計算し、hashが変わった譜面だけを最大50件のdelta batchへ送る。Projectionが変わらない場合はBest rowと公開更新時刻を変更しない。状態DBは正式個人スコアDBのschema、backup、formal save transactionへ含めない。

## APIとD1

認証済みrouteはADR 0006のApp Credentialからserver側で`player_id`を決定する。clientがPlayer IDを指定するfieldは持たない。

| Method | Route | 契約 |
|---|---|---|
| `POST` | `/api/v1/me/bests/batch` | 最大50件のupsert/delete。request retryは冪等でitem単位結果を返し、`UNKNOWN_CHART`だけをrejectして他itemを継続 |
| `POST` | `/api/v1/me/bests/snapshots` | expected countとmaster versionを持つstaging snapshotを開始 |
| `PUT` | `/api/v1/me/bests/snapshots/{snapshotId}/items` | chunk IDとdigestで冪等upload。live集合は変更しない |
| `POST` | `/api/v1/me/bests/snapshots/{snapshotId}/commit` | count、重複、chart存在、revisionを検証し、transactionで集合を置換 |
| `DELETE` | `/api/v1/me/bests/snapshots/{snapshotId}` | stagingをabortしてitem/chunkを削除 |
| `DELETE` | `/api/v1/me/bests` | 公開Bestとpending snapshotを削除。Player、公開ID、Credentialは維持 |

D1は`songs`、`charts`、`web_master_metadata`を共有masterとして持ち、`player_chart_bests.chart_id`を外部キーで`charts`へ接続する。公開集合はPlayerごとの`best_sync_revision`で競合を検出する。snapshotは24時間でexpireし、各snapshot操作時にexpired/aborted stagingを遅延cleanupする。

full snapshotは`BEGIN → staging upload → validation → atomic replace → cleanup`で実行する。途中upload、invalid item、`UNKNOWN_CHART`、件数不一致、stale revisionではlive集合を変更しない。空snapshotは有効で、commit時に公開集合を空へ置換する。同一chunk ID・同一内容のretryとcommit response loss後のretryは冪等である。

## master identityと配布

`master/song_identity_registry.json`は既存配布masterのcanonical表記とalias表記を同じ既存`song_id`へ固定する。M4 masterの通常生成はregistryに未登録のpresentationを推測採用せず停止する。`chart_id`は固定済み`song_id + play_style + difficulty`の`stable_identity_id_v1`から生成する。contractはUnicodeをそのままUTF-8でNUL区切りし、SHA-1先頭16桁を既存prefixへ付ける現行互換方式で、golden testを持つ。

本番Webは`.github/web-master.json`で固定した検証済みReleaseのM4 master DBを取得・検査し、`master.d1_export`で`songs`、`charts`、`master_version`の冪等upsert SQLを生成する。Web専用のsong/chart IDは作らない。[本番Webの固定入力](../../master/README.md#本番webの固定入力)を参照。

## 同期操作と状態

設定画面の利用者向け名称は「公開データの同期」「公開データを削除」とする。正常な同期状態は状態名と最終同期で示し、対処が必要な状態では理由を表示する。削除確認では同期OFFと、プレイヤー情報・公開URL・認証情報・ローカル保存データを保持することを明示する。

- OFFではローカル保存を継続し、設定画面表示を含むWeb requestを停止する。Player identity、Credential、公開済みBestを維持し、公開プレイヤー名は非秘密のlocal identity metadataから表示する。
- 初回ON、OFFからON、bulk restore、repairは現在のcapture由来集合をfull snapshotで再整合する。
- 現行契約（[16](16_web_historical_best.md)）では上記通常入口を追加・改善merge再送とする。空DB/manifest復元でも再開でき、既存Web Bestを保持する。snapshotは別の明示置換操作に使い、atomic replace-setと空snapshot有効性を維持する。全Playerで旧batch/無許可snapshotを拒否する。
- network error、timeout、429、5xxは5秒、15秒、30秒、1分、5分を基準に±20% jitterで最大5回自動retryする。
- 401/403は`AUTH_INVALID`へ接続し、自動retryと自動Player再登録を行わない。
- 設定画面の同期ON/OFFと公開プレイヤー名は設定保存時に確定する。未登録時は公開プレイヤー名をregistrationへ渡し、登録済みでは`PATCH /api/v1/me`で名前だけを更新する。
- 現行契約（#213）では[14](14_google_player_recovery.md)の単一App入口でWeb登録/ログインし、同期は停止/再開ボタンで即反映する。公開名編集/アカウント全削除は[Webマイプロフィール](15_web_my_profile.md)。設定保存/同期再開では名前をPATCHしない。Web名前編集でBest日時や同期ON/OFFを変更しない。
- `AUTH_INVALID`では`認証情報を確認`から影響を明示した確認ダイアログを表示し、利用できないlocal identityを削除した場合は同期をOFFにする。新しいPlayerの自動作成や再登録を促す表示は行わない。
- 公開ページの閲覧導線は`REGISTERED`と`AUTH_INVALID`で読み出せる公開IDを使用する。`AUTH_INVALID`でも認証不要の公開ページを開けるが、同期・公開データ削除は許可しない。
- deltaの`UNKNOWN_CHART`は該当譜面をdeferredに保ち、他itemを同期する。ユーザー操作を要求せず、対象がそれだけなら「今すぐ同期」を無効にする。
- 公開Best削除成功後は同期をOFFにし、同じPlayerへ再度ONにしたときfull snapshotで再公開する。
- WindowsアプリはDBの実行環境に合わせ、本番ではproduction Worker origin、開発では`https://ddrgp-scorelog-dev.tts1374.workers.dev/`を既定接続先とする。`DDRGP_WEB_API_ORIGIN`はHTTPS overrideを受け付け、開発環境だけ画面・API検証用のloopback HTTPも明示指定できる。Google実認証は14/15の固定HTTPS callbackで行う。開発環境から`ddrgp-scorelog.tts1374.workers.dev`と`ddrgp-scorelog-identity-api.tts1374.workers.dev`へのoverrideは、portやhostの大文字・小文字によらず開発の既定接続先へ戻す。

## D1 Free枠の確認

client chunkは50件、server上限は250件である。snapshot chunk uploadは、重複確認1 queryと、chunk metadata・全itemをJSONから投入する2 statementのtransactionで、件数に比例したD1 statementを発行しない。deltaも全itemのmaster/current Best確認を1 query、変更分upsert・delete・revision更新を3 statementのtransactionで処理する。

2026-09-21のcurrent master 9,801譜面とwireframe代表値862譜面について、認証、lazy cleanup、snapshot状態確認、transaction内statementを含む実装経路を数えた結果は次のとおり。D1 planの具体上限値はappへhard-codeしない。

| 操作 | HTTP request | D1 statement実行 | 変更集合を空から公開するときのrow write/delete上限 |
|---|---:|---:|---:|
| 通常差分1〜50譜面 | 1 | 6 | 認証利用時刻1 + Best最大50 + Player公開時刻1 |
| Projection不変 | 0 | 0 | 0 |
| 862譜面full snapshot | 20（begin + 18 chunk + commit） | 206 | 2,647 |
| 9,801譜面full snapshot | 199（begin + 197 chunk + commit） | 1,996 | 30,001 |

full snapshotのrow数はrequestごとのCredential利用時刻、snapshot 1、chunk metadata、staging item、live Best、Player公開時刻、commit guard/status、staging cleanupを合算した上限である。既存live集合と内容が同じcommitではlive BestとPlayer公開時刻を書き換えないため減少する。通常利用はプレー回数ではなく、実際にProjectionが変わったchart数へ比例する。
