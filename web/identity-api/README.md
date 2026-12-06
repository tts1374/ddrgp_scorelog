# GP Score Log Web application

Player identity、自己歴代Bestの追加・改善同期、公開Player Data、Google認証付きWeb管理を、同一Cloudflare Worker / D1 / originで提供します。React frontendはCloudflare Static Assetsとして同時にbuildします。認証・管理の正本は設計14/15/16とADR 0012です。

## TOPページ

`/`はアプリのダウンロードと利用ガイド、記録と Web 連携を始める 3 ステップ、PC アプリと Web でできることを案内します。右上の「マイページ」からログイン・プロフィール管理へ進めます。有効なWebログインと連携済みPlayerがある場合は、自分の公開ページ`/player/{public_player_id}`へ移動します。未ログイン、期限切れ、未連携の場合は案内ページを表示します。TOPの表示・移動は`no-store`で扱い、アカウントの作成や連携は開始しません。

## 公開Player Dataの閲覧

公開ページ（`/player/{public_player_id}`）はプレイヤーバナーと「自己ベスト」「フレアスキル」の2ビューで構成され、記録を「自己ベスト」と表示します。URLで`mode`を省略した場合は`mode=level`として、選択したSINGLE / DOUBLEの現行譜面で公開された自己ベストがある最大Lv（対象がなければLv.1）を初期表示します。バージョンや曲名検索に切り替えられ、空の曲名検索では全譜面を表示します。「—」は公開記録がないことを表し、未プレーを意味しません。有効なURLの条件は初期値より優先し、ページ内ではSINGLE / DOUBLEごとに選択Lvを保持します。削除曲の記録は初期Lvの算出に含めません。SCORE / EX SCORE / CLEAR / FLAREはそれぞれの最高記録で、異なるプレーの値を表示する場合があります。

レベル探索では、積み上げ達成状況バー直上の`RANK`・`CLEAR`・`FLARE`タブで現行譜面の達成内訳を切り替えられます。

「続きを見る」の通信が失敗しても表示済みの一覧は残り、「続きをもう一度読み込む」で同じ追加ページを再試行できます。Flare Skillは各カテゴリの上位10件を表示し、対象が10件を超えるカテゴリの「全N件を見る」から全対象（最大30件）を確認できます。展開しても集計値は変わりません。

タブ・SINGLE / DOUBLE・探索方法・レベル・バージョン・並び順は、ブラウザの戻る・進むで復元できます。検索文字は現在の履歴項目を更新し、1文字ごとの履歴を増やしません。公開ページの「GP Score Log」ロゴからTOPへ、右上の「マイページ」から管理画面へ移動できます。

## 配色と画面幅

トップ、公開Player Data、管理・確認・失敗画面、HTTP 404は、端末・ブラウザーの明暗設定に初期表示から自動追従し、表示中の変更にも追従します。明暗情報がない場合はライトです。製品内の切替操作や選択値保存はありません。

`public/theme.css`の青アクセントと冷たい中立背景、パネル、補助文字を共通化しています。SCORE・EX・集計値は本文色、成績バッジ・ランプ・カテゴリ色はAppと同じDDR WORLD公式準拠の明暗色を使用します。パネルは6px角丸、内側余白はDesktop16〜24px／mobile12〜16px、主要操作はDesktop36〜40px／mobile44pxを基準とします。Desktopの表・Flare3カテゴリ、680px以下のカード・縦積みを維持し、mobileカードでは曲・譜面の下にSCORE／EXを2列、RANK／CLEAR／FLAREを3列で表示します。詳細は[Web Player Data設計](../../docs/design/13_web_player_data.md)を参照してください。

## Local validation

```powershell
cd web\identity-api
npm ci
npm run check
```

`check`は型検査、Worker + local D1 test、React test、production buildを実行します。browser smokeはChromiumを準備したうえで`npm run test:e2e`を実行します。browser用buildは`e2e` modeで認証用のダミー値を設定し、Cookie取得後のトップページ表示も検証します。通常のproduction buildにはダミー値を設定しません。

## Local development

Windows Debugアプリの既定接続先はHTTPSのdev Workerです。local Webは画面・APIの検証用で、Google実認証は固定HTTPS callbackを持つdev Workerで行います。Windowsからlocalを選ぶ場合は`DDRGP_WEB_API_ORIGIN=http://127.0.0.1:5173/`を明示します。既存local環境で設定・migrationが古い場合も、次の`npm run dev`で準備をやり直して起動します。build済みのpreviewを使う場合は準備後の再build・再起動が必要です。

repository rootの`databases/ddrgp-master.sqlite`と`uv`を準備し、このdirectoryで次を実行します。

```powershell
npm run dev
```

開発用secretをGit対象外の`.dev.vars`へ生成し、再起動時は既存secretを再利用します。`PUBLIC_WEB_ORIGIN`はlocal用に設定します。local masterを`data/master/ddrgp-web-master.local.sql`へexportし、migrationとともに`.wrangler/development`配下のlocal D1へ適用します。Viteも同じ保存先を使用し、`http://127.0.0.1:5173`で起動します。準備だけを実行する場合は`npm run dev:prepare`を使用します。browser E2Eは`--mode e2e`で起動し、別の`.wrangler/e2e`を使用します。build済みfrontendを手動確認する`npm run preview`は開発用D1を使用します。

Windowsアプリの「アカウントを作成・引き継ぐ」からWebの「Googleで続ける」を選びます。Google認証後、未登録なら作成確認、登録済みなら引き継ぎ確認へ進みます。Googleアカウントと手元のアプリの照合コードを確認し、明示承認後にアプリが認証情報を保存・activationします。アプリで連携が完了すると同期ONになり、このPCの自己ベストをWebに送ります。公開名は`/my/profile`で編集します。Googleメールアドレスは本人向け管理画面にだけ表示されます。

Google実通信の手動確認には本番と分離したHTTPS開発Worker/D1、開発専用のGoogle Web client、当該HTTPS originの固定callback `/api/v1/auth/web/google/callback`、Googleテストユーザーを用意します。`GOOGLE_CLIENT_ID`、`GOOGLE_CLIENT_SECRET`、独立した32 byte以上の`APP_AUTHORIZATION_SECRET`を開発環境に設定します。本番client/secret/D1を流用しません。Desktop clientやWindows loopback callbackへ置き換えません。これらの設定とテストユーザーなしでは実OAuthを検証できません。ローカルHTTPはmock・fixtureの検証用です。自動UIテストは認証APIの応答をmockし、Google実通信を代替した成功とは扱いません。

`/my/profile`、`/my/app-connect`、`/my/account-delete`、`/my/public-data-delete`、`/my/auth-error`はWorker-firstのno-store管理画面です。Google選び直しで未保存入力と確認checkboxを破棄します。Google解除は利用できるアプリの「Web連携」から開始し、アカウント全削除はAppなしでもWebから同じGoogleを確認して行えます。どちらもGoogleの選択だけでは確定しません。`/player/{public_player_id}`はログイン不要です。公開Player Dataの右上にある「マイページ」から`/my/profile`へ移動できます。未ログイン時はGoogleログインの案内を表示します。ログイン済みで公開プロフィールがある場合は、マイページの右上にある「公開ページ」から自分の公開Player Dataへ移動できます。

管理画面の「GP Score Log」ロゴはトップ `/` へ移動します。連携済みのマイページでは、公開URLのコピー・公開プレーヤー名の変更・PC アプリとの連携案内と公開データ更新、Google アカウントの管理、公開記録・アカウントの削除を確認できます。

## Cloudflare setup

### HTTPS開発Worker / D1

`wrangler.jsonc`の`dev`環境は、`ddrgp-scorelog-dev`と`ddrgp-scorelog-web-db-dev`を使用します。開発originは`https://ddrgp-scorelog-dev.tts1374.workers.dev`です。既定環境は本番のままです。開発用のmigration・master投入には`--env dev --config wrangler.jsonc`を指定します。

```powershell
cd web\identity-api
npx wrangler d1 migrations apply DB --remote --env dev --config wrangler.jsonc
npx wrangler d1 execute DB --remote --env dev --config wrangler.jsonc --file ../../data/master/ddrgp-web-master.dev.sql
```

開発master SQLはrepository rootで`uv run python -X utf8 -m master.d1_export --master-db databases/ddrgp-master.sqlite --output data/master/ddrgp-web-master.dev.sql`により生成します。

Cloudflare Vite pluginはbuild時に環境を選び、選択済みの設定を`dist/ddrgp_scorelog/wrangler.json`へ出力します。開発作業用PowerShellで次を実行し、出力設定のWorker名とD1 IDがdevであることを確認してからdeployします。別環境のbuildを行うと同じ出力設定が更新されるため、deploy直前にdev buildを行います。

```powershell
$env:CLOUDFLARE_ENV = 'dev'
npm run build
npx wrangler deploy --dry-run --config dist/ddrgp_scorelog/wrangler.json
npx wrangler deploy --config dist/ddrgp_scorelog/wrangler.json
```

開発Workerにも独立した`CREDENTIAL_PEPPER`、`APP_AUTHORIZATION_SECRET`、開発Google clientの`GOOGLE_CLIENT_ID`、`GOOGLE_CLIENT_SECRET`を設定します。Googleの承認済みredirect URIは`https://ddrgp-scorelog-dev.tts1374.workers.dev/api/v1/auth/web/google/callback`です。Windows Debugアプリは既定でこのdev Workerへ接続するため、起動時の設定は不要です。接続先を明示固定・変更する場合は`DDRGP_WEB_API_ORIGIN`を指定します。開発環境の準備・公開は明示依頼された場合だけ行います。

### 本番Worker / D1

1. `wrangler.jsonc`の既存D1 bindingと`PUBLIC_WEB_ORIGIN`をproduction環境に合わせる。初期production originは`https://ddrgp-scorelog.tts1374.workers.dev`である。
2. 公開用Workerへ`CREDENTIAL_PEPPER`、`APP_AUTHORIZATION_SECRET`、`GOOGLE_CLIENT_ID`、`GOOGLE_CLIENT_SECRET`を設定する。digest/認証用secretは互いに異なる32 byte以上の値にする。Google Web clientのcallbackは当該originの固定HTTPS callbackとする。利用する全Worker originに同じ新契約を適用し、匿名登録や通常置換を迂回できる旧APIを公開しない。本番OAuth設定、remote D1変更、deployは別途明示された公開作業で実施する。

   ```powershell
   npx wrangler secret put CREDENTIAL_PEPPER
   npx wrangler secret put APP_AUTHORIZATION_SECRET
   npx wrangler secret put GOOGLE_CLIENT_ID
   npx wrangler secret put GOOGLE_CLIENT_SECRET
   ```

3. repository rootで固定したreference masterを取得・検査し、同じcheckoutの曲名検索用別名・フレアカテゴリを含むshared master SQLをexportする。出力先は未作成directoryにする。

   ```powershell
   uv sync --frozen --extra dev
   uv run pytest tests/test_web_deploy_workflow.py tests/test_web_master_input.py tests/test_master_identity_registry.py tests/test_ac_history.py
   uv run python -X utf8 -m master.web_input --pin .github/web-master.json --output-dir data/web-deploy-master
   ```

4. 取得・checksum・metadata・DB・export検証の成功後、明示的に許可された本番適用として、このdirectoryでmigration、shared master SQL投入、Worker deployを順に実行する。SQLが固定masterのsong/chart identityと`master_version`、checkoutの検索key・別名、既存互換のフレアカテゴリを反映する。各commandの成功を確認してから次へ進み、失敗時は後続を実行しない。

   ```powershell
   npm run migrate:remote
   npx wrangler d1 execute DB --remote --file ..\..\data\web-deploy-master\ddrgp-web-master.sql
   npm run deploy
   ```

main更新時の`deploy-web.yml`も`.github/web-master.json`で固定した検証済みGitHub ReleaseのmanifestとM4 master DBを取得・検査し、上記の適用順を実行する。M4 master DBはローカルCLIまたはJacket Catalog Collectorで生成する。M5b jacket reference catalogとの整合・収集・代表RESULT確認を完了し、同じReleaseに3資産を揃えた後、pinの更新PRでRelease tag、manifest・DBのchecksumとversionをreviewする。[固定対象の更新手順](../../master/README.md#本番webの固定入力)を参照。

`CREDENTIAL_PEPPER`はApp Credential/session/proofのdigest、`APP_AUTHORIZATION_SECRET`は開始Appへの冪等Credential受領とWeb CSRFを支えます。raw secretやGoogle tokenをDB、Git、log、browser localStorageへ保存しません。設定値を失う、または入れ替えると既存認証や未完了操作の回復に影響します。

## API

| Method | Route | Authentication |
| --- | --- | --- |
| `POST` | `/api/v1/players/register` | 410 `REGISTRATION_MOVED_TO_WEB` |
| `GET` | `/api/v1/me` | `Authorization: Bearer <credential_id.secret>` |
| `PATCH` | `/api/v1/me` | 409 `WEB_PROFILE_REQUIRED` |
| `DELETE` | `/api/v1/me` | 409 `WEB_ACCOUNT_REQUIRED` |
| `POST` | `/api/v1/me/bests/batch` | 409 `HISTORICAL_BEST_REQUIRED` |
| `POST` | `/api/v1/me/bests/merge` | active App Credential |
| `POST` | `/api/v1/me/bests/snapshots` | App Credential |
| `PUT` | `/api/v1/me/bests/snapshots/{snapshotId}/items` | App Credential |
| `POST` | `/api/v1/me/bests/snapshots/{snapshotId}/replacement-review` | active App Credential |
| `POST` | `/api/v1/me/bests/snapshots/{snapshotId}/replacement-authorize` | active App Credential＋明示確認 |
| `POST` | `/api/v1/me/bests/snapshots/{snapshotId}/commit` | active App Credential＋置換許可 |
| `DELETE` | `/api/v1/me/bests/snapshots/{snapshotId}` | App Credential |
| `DELETE` | `/api/v1/me/bests` | 409 `WEB_PUBLIC_BESTS_REQUIRED` |
| `GET` | `/api/v1/public/players/{public_player_id}` | 不要 |
| `GET` | `/api/v1/public/players/{public_player_id}/bests` | 不要 |
| `GET` | `/api/v1/public/players/{public_player_id}/flare-skill` | 不要 |
| `GET` | `/api/v1/account/session`、`/api/v1/account/profile` | Web session |
| `PATCH` | `/api/v1/account/profile` | Web session＋Origin/CSRF |
| `POST` | `/api/v1/account/bests/deletion-start` | Web session＋Origin/CSRF（公開記録削除専用OAuth開始） |
| `POST` | `/api/v1/account/bests/deletion-cancel` | Web session＋Origin/CSRF（当該目的の未完了操作を取消） |
| `GET` | `/api/v1/account/bests/deletion-confirmation` | Web session＋公開記録削除専用proof |
| `DELETE` | `/api/v1/account/bests` | Web session＋専用proof＋Origin/CSRF＋`confirmed: true`＋`sync_stopped: true` |
| `POST` | `/api/v1/auth/web/logout` | Web session＋Origin/CSRF |
| `POST` | `/api/v1/auth/app-authorizations/{id}/web-start` | browser/session＋Origin/CSRF。空body `{}` は認証後に登録状況から操作を確定。明示 `intent` はその操作に固定 |
| `POST` | `/api/v1/auth/app-authorizations/{id}/approve` | Web session＋操作proof＋Origin/CSRF＋明示照合 |
| `POST` | `/api/v1/account/deletion-start` | Web session＋Origin/CSRF |
| `POST` | `/api/v1/account/deletion-confirmations` | Web session＋削除proof＋Origin/CSRF＋明示確認 |
| `DELETE` | `/api/v1/account` | Web session＋削除確認proof＋Origin/CSRF |

App authorizationのID/request secretは開始Appで固定し、raw request secretはWebへ渡しません。Web承認からCredentialは取得できず、アプリの保存・独立activation完了まで引き継ぎ完了と表示しません。通常logへ認証header/queryや本人emailを出力しないでください。

Best payloadに`player_id`とmaster metadataは含めず、認証済みcontextとD1 shared masterから解決します。通常mergeは追加・fieldごとの改善だけ、空集合やLocal削除でWeb Bestを消しません。snapshotは明示比較・確認で取得した10分TTLの一回限り置換許可とrevision checkを使ったatomic replace-setです。公開記録の削除は`/my/profile`から開始します。先にアプリの「Webへの送信を止める」を押し、Webで同じGoogleアカウントを確認してから、公開記録の削除を確定します。削除後にアプリの「Webへの送信を再開する」を押すと、このPCのcapture由来の自己ベストをすべて送り直します。Webからアプリの送信設定は変更しません。公開記録の削除はPlayer、Google連携、App Credential、公開URL、PC内のスコア履歴を保持します。削除と専用proof消費、未完了snapshotの無効化はatomicで行い、同じ消費済みproofの再試行は成功結果を返すだけで、再送済み記録を削除しません。空集合の削除ではrevisionと公開更新日時を変えません。migration `0008_public_best_deletion.sql`は既存OAuth要求を保護し、公開記録削除専用purposeを追加します。詳細は[設計16](../../docs/design/16_web_historical_best.md)を参照してください。

公開URLは`/player/{public_player_id}`です。Player固有metadataとPlayer summaryのbootstrap JSONをWorkerで安全に注入し、BestとFlare Skillはsame-origin Public APIから取得します。詳細は[`docs/design/13_web_player_data.md`](../../docs/design/13_web_player_data.md)を参照してください。
