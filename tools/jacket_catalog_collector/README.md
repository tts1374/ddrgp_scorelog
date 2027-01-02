# Jacket Catalog Collector (developer-only)

M5c のローカル jacket catalog 運用と、DDR WORLD公式ジャケットsnapshotの明示更新を支援する、公開 `DDRGpScoreViewer` とは独立した Windows WPF app です。master DB の明示更新、current-only coverage/review projection、監査可能なmanual review、DDR GRAND PRIX window候補の確認とmemory-only capture lifecycle観測を扱います。通常の公開app build、installer、Release、GitHub Actions artifactには含めません。

## 実行

Explorerから起動する場合は[`launch-jacket_catalog.bat`](launch-jacket_catalog.bat)をダブルクリックします。launcherはrepository rootとproject pathを自身の配置場所から解決し、管理者権限を要求してcollectorを起動します。

リポジトリrootで実行します。

ウィンドウの候補検索は Windows の限定照会権限で実行ファイル名とプロセス開始時刻を確認します。DDR GRAND PRIX が管理者権限で起動している環境では、限定照会でもアクセスが拒否される場合があるため、collector も管理者として起動した PowerShell から実行してください。権限不足で実行ファイル名やプロセス開始時刻を取得できないウィンドウは、候補件数に含めません。

```powershell
dotnet restore tools\jacket_catalog_collector\tests\JacketCatalogCollector.Tests\JacketCatalogCollector.Tests.csproj
dotnet build tools\jacket_catalog_collector\src\JacketCatalogCollector\JacketCatalogCollector.csproj --no-restore
dotnet test tools\jacket_catalog_collector\tests\JacketCatalogCollector.Tests\JacketCatalogCollector.Tests.csproj --no-restore
dotnet run --project tools\jacket_catalog_collector\src\JacketCatalogCollector\JacketCatalogCollector.csproj --no-build
```

appは実行ファイルの配置場所からrepository rootを解決し、processのcurrent directoryに依存せず `python -X utf8 -m master`、`python -X utf8 -m master.inspect`、`python -X utf8 -m tools.vision_poc.jacket_catalog_review_projection`、`python -X utf8 -m tools.vision_poc.jacket_reference_catalog`、`python -X utf8 -m tools.vision_poc.collector_result_text` を実行します。子processのstdout/stderrはWindows localeに依存させずUTF-8として扱います。Python環境には既存M4/M5bと同じ依存が必要です。

## 基本的な使い方

DDR GP Master Studio は Step 1「マスタ・公式更新」を開きます。左レールで工程や Library「全曲カタログ管理」へ移動できます。処理中は共通ヘッダーに状態を表示し、ほかの画面も閲覧できます。保存後に表示の再取得だけが失敗した場合は、共通ヘッダーの `状態を再取得` で再読込します。

1. 起動時に固定pathの曲情報DBとジャケット情報DBをread-onlyで検証・読込する。曲情報DBがない場合は `曲情報を更新` で作成し、曲情報DBが有効でジャケット情報DBがない場合はcurrent schemaの空catalogを自動作成する。
2. DDR GRAND PRIXを曲選択画面にし、Step 2「ジャケット収集」で `ウィンドウを検索` を押す。対象はプロセス名が `ddr-konaste` でクライアント領域が `1280x720` のウィンドウ。
3. 一覧でウィンドウを選び、`収集開始` を押す。右側の未収集曲一覧は収集時の目印として使う。
4. DDR GPで曲を移動し、`新しいジャケットを検出` と表示されたら `このジャケットを保存` を押す。session単位の自動保存を使う場合だけ、開始後に既定OFFのcheckboxを明示的に有効化する。
5. `このジャケットは保存済み` と表示されたら、DDR GPで次の曲へ移動する。終了時は `収集を停止` を押す。開始済みのframe処理と保存処理をdrainし、同じsessionの保留を最終retryした後、current projectionでmatchingを評価し、既存M5のjacket gateまたは#53の既存auto-confirm対象だけを1 transactionで反映してからprojectionを再読込する。

収集終了時の内部処理順は `保留確定 → matching評価 → auto-confirm一括transaction → projection再読込` です。画面には保存済み件数、新規登録件数、登録済み件数、反映失敗件数、保留件数を短く表示し、auto-confirmやcheckpointの内部件数は表示しません。完成済みDDR WORLD snapshotの`songs.jsonl`と32x32公式jacket画像をcurrent masterへ対応付けて公式feature masterを作り、収集したjacket特徴量へ既存のdistance threshold / ambiguity gateを適用します。他songと競合しないjacket top-1だけを`jacket_gate`として自動確定します。jacketで一意に決まらない行は、従来どおりprojectionの`exact_unique` / `alias_unique`だけを`ocr_title_artist_pair`として自動確定します。曖昧、候補なし、低confidence、評価失敗・評価不能、GP対象外などはjacket単独では自動確定せず、再読込後も未レビュー一覧に残ります。既存のauto/manual/rejected、revision、manual history、artifact、checkpointは上書きしません。同じ終了処理を再実行しても、同一根拠はno-opとして重複作成されません。

Step 1 は曲情報の更新日時・収録件数・今回追加した GP 対象曲数と、公式ジャケット情報の更新日時・取得曲数・保存画像数・保存先を表示します。`公式ジャケット情報を更新` は曲一覧を offset 0 から取得し、空ページで総ページ数が確定してから画像取得の進捗を表示します。取得をキャンセルすると request 境界で停止し、成功した場合に固定の保存先へ一式を反映します。

`公式ジャケット情報を更新` は差分更新です。一覧 HTML は毎回全ページ取得し、既存完成済み
snapshot と同じ URL の画像は署名・content type・SHA-256・byte size・安全な通常ファイル配置を
検証して再利用します。新規 URL や破損・欠損画像だけ HTTP 取得し、一覧から削除された曲・画像は残しません。
同一 URL の画像差し替えを反映する場合は、補助ボタン `全件を再取得` を押し、確認ダイアログで
承認してください。承認時だけ `--full-refresh` を実行し、キャンセル時は開始しません。
ボタン列は狭幅で折り返します。両操作で排他・進捗・取消・失敗時の既存 snapshot 保護を共用し、
HTTP は直列・最低2秒待機・自動リトライ0を維持します。完了結果は「新規取得」「既存再利用」の画像数を表示します。
件数の追加項目がない旧 v1 snapshot も読み込め、内訳がない場合は旧形式と表示します。

`曲情報を更新` で未登録曲を検出すると、DDR WORLD 全ページ取得前に「未登録の曲を確認して登録」カードへ全件を表示します。曲情報、公式枠、類似候補を確認してください。公式完全一致・類似候補なしは「新曲として登録」を仮選択し、類似候補あり・公式未掲載は未選択で待機します。「既存曲の別表記（alias）として紐付け」では、類似候補を先頭に並べた全既存曲から曲名で検索・選択できます。alias は既存 song_id を維持します。

全行の登録方法と alias の紐付け先が決まると、`確認済みの N 曲を登録してマスタ更新を続行` を押せます。Python の `master.identity_registry register` が全件を検証して登録簿を更新し、そのままマスタ更新を続行します。確認カードのキャンセルは登録簿と既存 DB を変更しません。登録後のマスタ更新中にキャンセルした場合も登録簿を復元します。登録後にマスタ更新が失敗した場合は登録済みの旨を表示するので、曲情報更新を再実行してください。完了通知の追記件数を確認し、`master/song_identity_registry.json` は必要に応じて自分で Git コミットしてください。

detectorの内部状態は通常画面へ表示しません。同じ画像が連続する間も未保存のstable候補は保存可能なまま維持し、保存後は次の曲へ移動する案内を表示します。自動保存は起動時・fresh session・resumeのたびにOFFへ戻り、端末設定へ保存しません。session再開とcatalog retryは開発者向けの内部経路として保持しますが、通常画面には表示しません。

## 新曲追加の標準運用

曲情報の更新前に、[マスタのAC収録歴確認手順](../../master/README.md#ac収録歴を含む通常のマスタ更新)に沿ってDDR GRAND PRIXフォルダの追加曲の曲版・AC初収録バージョン・根拠URL・確認日を確認し、`master/ac_history.json`を更新する。現在のAC削除曲も確認し、AC収録歴なし確認済みと資料不足・曲版不明を区別する。collectorは既存 `python -m master` を使用し、分類logicを重複実装しない。

`曲情報を更新`の完了表示には、今回追加した曲のAC分類結果・確認済み対象外・未解決理由を表示する。初回はGPフォルダの追加調査対象を表示する。ACフォルダ曲の分類は既存バージョンから引き継ぐ。詳細な根拠は、未作成の候補pathで生成したmasterを `master.inspect --previous-master <現行DB> --summary <新規summary>` で検査して確認する。分類保留を確認した後、アプリの候補master再読込・Web共有SQL出力／評価用DBへの適用による再取得も確認する。本番DB・D1への適用やdeployはこの検証に含めない。

新曲をdevelopment runtimeで利用可能にするときは、次の順序でmaster、M5b jacket reference catalog、Debug実機確認を揃えます。

1. Step 1 の `公式ジャケット情報を更新` を実行し、完成済みsnapshotの更新日時、取得曲数、保存画像数を確認する。
2. `曲情報を更新` を実行し、更新後masterで対象曲のcanonical title / artistと、取得できた譜面のplay style / difficulty / levelを確認する。既存song / chart IDが維持され、取得できない譜面を補完していないことも確認する。
3. DDR GRAND PRIXの曲選択画面で対象曲を順に表示し、`ジャケット収集` から各jacketを保存する。収集終了後、未確定行は `未レビュー` で対象曲を明示選択して一括反映する。
4. Library で対象曲が `収集済み` になり、current extractorの `auto_confirmed` または `manual_confirmed` referenceを持つことを確認する。
5. 現行runtime catalogにだけ残っているM7 result-text featureをcollector sourceへ取り込む。この操作はfeatureだけを履歴値のまま冪等追加し、reference、review履歴、catalog metadataは変更しない。

```powershell
python -X utf8 -m tools.vision_poc.jacket_reference_catalog import-result-text-features `
  --source-catalog databases\jacket-catalog-release.sqlite `
  --target-catalog databases\jacket-catalog.sqlite
```

6. collector source `databases/jacket-catalog.sqlite`を変更せず、未作成の候補pathへcurrent master binding済みcatalogを生成する。

```powershell
python -X utf8 -m tools.vision_poc.jacket_reference_catalog bind-master `
  --source-catalog databases\jacket-catalog.sqlite `
  --output-catalog databases\jacket-catalog-release.next.sqlite `
  --master-db databases\ddrgp-master.sqlite
```

7. 候補catalogとcurrent masterのschema、identity、master version整合をread-onlyで検証する。

```powershell
python -X utf8 -m tools.vision_poc.jacket_reference_catalog release-pair `
  --catalog databases\jacket-catalog-release.next.sqlite `
  --master-db databases\ddrgp-master.sqlite
```

8. 候補catalogで近似ジャケット棚卸しを生成する。対象曲が近似ペアへ入った場合だけ、共通譜面候補と既存M5 jacket matchのambiguity条件を確認し、不足しているM7 result-text featureの収集要否を判断する。近似ペアへ入らない曲へtitle / artist featureを一律追加しない。

```powershell
python -X utf8 -m tools.vision_poc.near_jacket_inventory `
  --catalog databases\jacket-catalog-release.next.sqlite `
  --master databases\ddrgp-master.sqlite `
  --output data\near-jacket-inventory\near-jacket-inventory.xlsx
```

9. Debug版Score Viewerを終了し、現行`databases/jacket-catalog-release.sqlite`を退避してから、検証済み候補を同pathへ切り替える。collector source、正式個人スコアDB、収集artifactは変更しない。
10. Debug版を起動し、対象曲ごとの代表RESULTでsong / chartが正しく解決されることを確認する。特定不可または別曲への解決があれば診断理由を確認し、reference data setを公開する前に解消する。

候補pathは毎回未作成の名前を使用します。`import-result-text-features`はbinding済みruntime catalogからcollector sourceへM7 result-text featureだけを取り込み、sourceの`master_version`設定有無は変更しません。runtime catalog全体をsourceへcopyせず、以後の候補はsourceから`bind-master`で一方向に生成します。`bind-master`は既存runtime catalogをin-place更新せず、候補生成と`release-pair`成功後にだけ利用先を切り替えます。Release buildは[`app/README.md`](../../app/README.md)の手順に従い、同じcollector sourceからbuild領域へcurrent master binding済みcatalogを自動生成してreference data setへ格納します。

## Issue #75 の通常画面表示契約

通常画面の見た目・配置・見出し・ボタン文言は [`jacket-catalog-collector-mock.html`](../../docs/wireframe/jacket-catalog-collector-mock.html) を正とします。レビュー画面の固有UIは #56 以降の契約を維持します。

- ヘッダーは `曲情報: <更新日時> 更新` と `ジャケット情報: v<version>` を表示する。更新日時はmaster metadataの`generated_at`であり、DBファイルのmtimeではない。
- Step 1 は公式snapshotの更新日時、取得曲数、保存画像数、固定配置先を表示する。未作成時は未作成として表示し、snapshot ID、source URL、hash、内部診断は通常画面へ出さない。
- Library は `収集済み`、`レビュー待ち`、`未収集`、`曲未特定`、`曲情報外` を表示する。収集状態で絞り込み、曲名・別名・アーティスト・曲 ID で検索できる。曲を選ぶと登録済みreferenceの画像、状態、登録経路、登録日時を確認できる。
- 一覧では曲名とアーティスト、収集状況、`M7 result-text` を表示する。選択曲の `曲の詳細` で登録ジャケット数、理由、曲 ID を確認できる。
- 状態・理由に未定義値があれば処理を止めず `不明: <内部値>` と表示する。詳細な診断はlocal logで確認する。
- 曲名・アーティストのOCR文字列は現行collectorの取得契約にないため、通常収集画面では未取得として表示する。OCR表示は別Issueの対象とする。

`収集を停止`以外の停止（window終了、resize、device loss、capture failure、例外、collectorのwindow close）では安全停止だけを行い、自動catalog retryは開始しません。artifact、source/crop、manifest、checkpointと保留件数は保持されます。互換なsession IDを使う開発者向け内部経路では、captureやwindow再選択を行わず、そのsessionのidentityとartifactを検証してから保留だけを明示retryできます。drift、非互換checkpoint、artifact破損はcatalogを変更せず拒否します。

## Issue #78 実環境確認

1. DDR GPを終了した状態でcollectorを起動し、`ウィンドウを検索` を押す。候補が0件になり、`収集開始` が無効であることを確認する。
2. DDR GPを起動して曲選択画面にし、`ウィンドウを検索` を押す。`ddr-konaste / 1280x720` の候補を選択して `収集開始` を押し、ライブプレビューが更新されることを確認する。
3. preview、ジャケット検出、明示保存または既定OFFの自動保存、`収集を停止`を従来どおり確認する。
4. 収集中にDDR GPを終了する。対象window消失として安全停止し、自動再接続・自動再開・自動catalog retryを行わず、既存artifact/checkpointを保持することを確認する。

## Fixed master/catalog paths

repository rootはアプリ配置場所の親directoryを`.git`まで探索して決定します。collectorが所有する正本は次の2ファイルだけです。

```text
<repository-root>/databases/ddrgp-master.sqlite
<repository-root>/databases/jacket-catalog.sqlite
```

公式ジャケットsnapshotの固定rootは次の構成です。取得中は隣の`.incomplete` rootを使い、検証成功時だけ固定rootを一式で置き換えます。起動時の既存snapshot読込はread-onlyです。pageはoffset 0から連番で取得し、楽曲行を含むpageだけを保存します。正常な公式構造を持つ0件pageを終端確認とし、終端pageはsnapshotのpage数・曲数・保存HTMLへ含めません。安全上限は100 page requestで、HTTP、content type、構造検証、楽曲行解析の失敗や上限超過では既存snapshotを維持します。

```text
<repository-root>/data/ddrworld_music_snapshot/
<repository-root>/data/ddrworld_music_snapshot.incomplete/
```

初期提供された `data/ddrworld_music_snapshot/20260718-official-v1/` の内容は、利用開始前に
固定root直下へ手動配置します。collectorはこの移行や削除を行いません。snapshotがない場合は
公式情報を利用可能扱いにせず、理由を表示します。

公式snapshotの表示はmanifestの一意local pathから保存画像数を算出するため、旧v1の
成功image record数を `stored_jacket_count` に持つ初期snapshotも読み込めます。

収集終了時のjacket gateは、固定rootの完成済みsnapshotをread-onlyで読み、DDR WORLD公式32x32
jacket画像を照合先に使います。snapshotがない場合はauto-confirmを完了扱いにせず、理由を表示して
手動レビュー経路へ残します。

起動時はmasterをstrict read-onlyで検証します。masterがない場合は曲情報なしで起動を継続し、masterが非互換・破損・読取不可の場合は理由を表示してcatalog作成と収集を開始しません。有効なmasterがありcatalogがない場合だけcurrent schemaの空catalogを作成します。既存catalogは必ずread-only検証し、非互換・破損・読取不可でも空DBへ置換しません。developer-onlyの収集用catalogは`master_version`未設定を許容し、projection、coverage、observationの保存前検査・ingest・receipt検証、auto-confirm、manual reviewで同じsource catalogを継続利用します。schema、catalog identity、created-at、contentは引き続きstrictに検査し、runtime feature loaderとrelease pairはmasterへbind済みのcatalogだけを受け付けます。

旧`database-paths.v1.json`、`data/`配下の既存DB、任意pathのDBは参照・コピー・移動・自動migrationしません。旧設定ファイル自体も自動削除しません。master更新のbuild、inspect、atomic publish成功後は、固定master/catalogからprojectionを再読込します。

## Master update boundary

`曲情報を更新` は固定master pathをtargetとして、次の順序を固定します。

1. 既存targetが非空なら、network/buildより前に `python -X utf8 -m master.inspect` で互換性を確認する。0 byte fileは明示placeholderとして許可する。
2. OS temporary directoryで `python -X utf8 -m master --output <staging>` を実行する。
3. stagingだけを `python -X utf8 -m master.inspect` し、version、source hash、generated_at、song/chart/GP件数を読む。
4. inspection成功後にだけtarget親directoryを作り、同じdirectoryのpublish fileをatomic renameしてtargetへ公開する。
5. failure/cancel/publish failureではstaging、summary、publish fileを削除し、新規targetのためだけに作った空parentも削除する。取消時は子process treeの終了とstdout/stderr drainを待ってからcleanupする。

既存のcompatible targetまたは0 byte targetは、build/inspection/publish成功前には変更しません。diagnosticはUI状態とprocess stderrに限定し、部分DBを保持しません。実network成功は通常testの条件にせず、processとpublisherをfakeにしたtestで境界を固定します。

## Projection and manual review contract

UIはcatalog SQLite tableを直接読みません。Python projectionがmasterとcurrent catalog schema version 1をstrictかつread-onlyで検証し、UTF-8 stdoutへprojection version 6の単一JSONを出します。temporary projection fileは作らず、stderrは診断専用です。旧catalog schemaや旧projection versionはfallback表示せずunsupportedとして拒否します。

```powershell
python -m tools.vision_poc.jacket_catalog_review_projection `
  --master-db databases\ddrgp-master.sqlite `
  --catalog databases\jacket-catalog.sqlite `
  --artifact-root data\jacket_catalog_collector
```

top-level必須fieldは `projection_schema_version`、`master`、`catalog`、`coverage`、`songs`、`review_references` です。catalog objectはidentity、schema version 1、created-at、current feature extractorを持ち、旧互換専用のmigration/capability fieldは持ちません。current v1 catalogには、M7 result title/artist画像特徴量を照合用に保持する `result_text_features` tableも含まれますが、collectorのprojection/UIはこのtableを直接解釈・更新しません。song rowはcanonical title/artistに加えて必須のtitle alias一覧を持ち、未レビュー下書きのtruth song検索へ利用します。review rowはcurrent status/song、notes、登録経路、実行時刻、artifact/checkpoint照合済みのnullable `source_image_path` とversion付き `candidate_evaluation` を持ちます。`candidate_evaluation` はpersisted status/revision、observation ID、jacket preview path、OCR title/artistとconfidence、候補song/reason、failure分類を持ちます。C# loaderは全object/arrayの未知field、必須field、型、coverage histogram、review status、候補/history、candidate分類、revision連続性、schema、分母整合をstrictに検査します。coverage statusは分母・histogramと整合する限り未知値も保持し、画面で `不明: <内部値>` と表示します。unsupported version、空/truncated stdout、Python非0終了は部分表示しません。`reason`、`note`、`candidate.reason`、`observation_status` はopaque診断文字列として保持します。

表示とfilterは、GP対象songを `referenced` / `needs_review` / `uncollected` / `unresolved` の同じ分母・status histogramで数えます。保存済みの`auto_confirmed` / `manual_confirmed`は、後発のmaster・extractor差分だけでは通常画面上の`referenced`から`needs_review`へ戻しません。orphanと候補なし未割当観測は通常の曲集計とは別に扱い、保存済みstatus、revision、historyは変更しません。生成中にmaster/catalogのfile identity、size、mtime、hashが変わった場合はsnapshot混在を拒否します。ジャケット照合のcurrent master identity検証とruntime feature loaderの利用可否は、この表示制御とは別に厳格に行います。

既存のcatalog反映用manual review serviceは、projectionのrevision/current status/current song/current notesをpreconditionにし、複数行の`confirmed` / `rejected`だけをPython側の1 transactionで更新します。1行でもvalidationまたは競合に失敗した場合は全行をrollbackし、未レビュー・`hold`はcatalogへ反映しません。同じ内容の再実行はno-opとして安全に収束し、候補、expected song、OCR rawは明示選択へ昇格しません。下書きは `data/jacket_catalog_collector/manual-review-drafts.v1.json` に保存し、catalog反映成功後に対象行だけ削除します。

### 未レビュー下書き

`未レビュー` タブは、catalogへ未反映の `needs_review` / `unresolved` / `orphaned` rowを表示し、title ROI、artist ROI、`status`、`truth song`、`notes`を1行ずつ編集します。自動登録済み（`auto_confirmed`）、manual確定済み（`manual_confirmed`）、reject反映済み（`rejected`）は表示しません。下書きのstatusは `unreviewed` / `confirmed` / `rejected` / `hold` で、truth songを選ぶと `confirmed` になり、`confirmed` はsong ID必須、`rejected` はsong IDを空にします。statusだけを変更しても未反映rowは一覧から消えません。

保存先は `data/jacket_catalog_collector/manual-review-drafts.v1.json` です。ファイルには `observation_id`、`status`、`truth_song_id`、`notes`だけを保存し、再読込後も下書きを復元します。未レビュー側の一括反映は`confirmed` / `rejected`だけを対象にし、`unreviewed` / `hold`は残します。Master検索はcanonical title、title alias、canonical artist、song IDの順に、exact title、exact alias、title prefix、title partial、artist、IDの固定順位で行い、fuzzy matchingは行いません。ROIは既存のimmutable `source.png`を画面内で切り出し、追加の画像生成物は作りません。

### Manual review XLSX export

current projectionから未反映の`needs_review` / `unresolved`だけを、画像埋め込みの単一XLSXへ出力できます。保存先は明示指定した任意の`.xlsx`ファイルで、catalog、Master、下書き、source画像は変更されません。`source.png`がcatalog identity、feature/composite identity、checkpoint、画像hashの検証を通過しない対象は、画像を省略せずexportを拒否します。capture時点のmaster version/source hashだけが後から変わった対象は、保存済みのartifact/checkpointを検証できる限りレビュー画像を表示・exportします。ただしcandidate評価はcurrent masterとのidentity driftとして未確定のまま扱います。

```powershell
python -m tools.vision_poc.jacket_catalog_review_projection `
  --master-db databases\ddrgp-master.sqlite `
  --catalog databases\jacket-catalog.sqlite `
  --artifact-root data\jacket_catalog_collector `
  --manual-xlsx-output data\jacket_catalog_collector\manual-review-export.xlsx
```

XLSXは`Manual Review`（`observation_id`、埋め込み`title_roi` / `artist_roi`、`status`、`truth_song_id`、`notes`）、`Master Songs`（current Master全曲）、`Metadata`（XLSX schema/export ID/catalog version/master version/export日時/対象件数）の3 sheetです。編集対象は`status`、`truth_song_id`、`notes`だけで、`status`は`unreviewed` / `confirmed` / `rejected` / `hold`の選択式です。既存XLSXは、WPFの標準保存ダイアログで確認した場合に上書きされます。

Step 3 の `XLSX エクスポート` から、標準保存ダイアログで保存先を選べます。既定の表示先は `data/jacket_catalog_collector` です。起動時の読込や他の処理と重なる場合、XLSX と DB 反映のボタンは無効になります。

### Manual review XLSX import

編集済みXLSXは、Step 3 の `XLSX インポート` から選択できます。import対象は`Manual Review`の`observation_id`、`status`、`truth_song_id`、`notes`だけで、ROI画像、catalog、Master、review history、確定状態は読み書きしません。`Manual Review`、`Master Songs`、`Metadata`の存在、schema version、必須column、observation ID、status、current Masterのsong ID、Metadataの対象件数を全件検証します。catalog versionとMaster versionは、export時とcurrentの差だけでは拒否しません。

1行でも不正なら、XLSXの行番号、observation ID、理由を表示し、メモリ上・保存済みの下書きを変更しません。全行の検証成功後にだけ、既存の`manual-review-drafts.v1.json`へ一括保存し、画面へ下書きを再適用します。同じXLSXを再importしても同じ下書き値へ収束します。catalog writer、review transaction、history追加はimportから呼び出しません。

CLIで同じread-only検証を行う場合は、次の形式です。

```powershell
python -m tools.vision_poc.jacket_catalog_review_projection `
  --master-db databases\ddrgp-master.sqlite `
  --catalog databases\jacket-catalog.sqlite `
  --artifact-root data\jacket_catalog_collector `
  --manual-xlsx-input data\jacket_catalog_collector\manual-review-export.xlsx
```

### レビュー済み訂正

`レビュー済み` タブは、`auto_confirmed` / `manual_confirmed` / `rejected` のcurrent status、current song、下書き予定status/song、notes、登録経路、実行時刻を表示します。予定statusは `unchanged` / `confirmed` / `rejected` / `hold` です。`unchanged` はcurrent status/songを維持し、notesだけの変更はnotes更新として反映します。`hold` はstatus/song/notesを一切反映せず、下書きを残します。song変更、confirmedとrejectの相互変更、notes変更は未レビュー行と同じ一括transactionで処理し、成功した行の下書きだけを消去します。

`unresolved` observationは `data/jacket_catalog_collector` のmanifest/source/crop/checkpointとcatalog rowのidentity/version/hashを照合してから、既存 `tesseract-autocontrast-v1` とM4 title-primary/artist tie-breakerへread-onlyで通します。`exact_unique`、`alias_unique`、`ambiguous`、`no_candidate`、`low_confidence`、`evaluation_failed`、`evaluation_unavailable`、`not_eligible`を丸めず表示し、候補filterと安定sortを提供します。候補表示はcatalog writerを呼びません。

### Step 3 の AI 候補下書き補助

`AI 候補を取得` を押すと、検証済みの未レビュー観測から、song-select の曲名・アーティスト ROI とジャケット crop、候補の ID・正式曲名・アーティストを Gemini Decisions API に送信します。AI 評価には Python の `decisions` extra と、起動プロセスの `GEMINI_API_KEY` が必要です。環境変数が空の場合も、手動レビューと XLSX を使えます。

既存候補が 0 件の場合だけ、現行の未収集曲を `song_id` の Ordinal 昇順で最大 100 曲まで候補にします。候補があれば末尾に `NONE_OF_THE_ABOVE` を追加して評価します。未収集曲もない場合は API を呼ばず、レーン B で手動レビューできます。

`GEMINI_API_KEY` を設定済みの PowerShell から、AI 評価用の依存を含めて起動します。

```powershell
uv run --extra vision --extra decisions dotnet run --project tools/jacket_catalog_collector/src/JacketCatalogCollector/JacketCatalogCollector.csproj
```

誤同定防止ゲートを通過した候補はレーン A に表示します。曲を変更するときは、その行の `編集` を開きます。反映する行だけ選択し、確認画面の観測 ID と曲名を確認してから反映します。レーン B では ROI と上位候補を確認し、手動検索または却下で下書きを編集できます。保留とメモは `詳細・保留 / メモ` から編集します。`手動下書きを一括反映` で DB に反映します。XLSX のインポートは下書きへの取込みです。

参考候補の保存先は `data/jacket_catalog_collector/ai-review-suggestions.v1.json` です。現行 projection v7 の入力世代と観測の revision を照合し、手動・XLSX 下書きのある行はレーン B に表示します。補助 JSON としきい値の詳細は [AI 候補下書き補助の仕様](../../docs/wireframe/collector-release-workflow-spec.md#ai-候補下書き補助子-3) を参照してください。

### Step 4 近似 M7 収集

1. `すべてのペア` または `欠落ありのみ` を選び、比較カードから登録する曲を選択します。ペアは共通譜面を持つ近似ジャケットです。欠落曲数は同じ曲を一度だけ数えます。
2. ライブの場合は `検索` でクライアント領域が 1280×720 の `ddr-konaste` を検索し、対象を選びます。RESULT が表示されたら `RESULT 画面を取り込む` を押します。ローカルの場合は `PNG を選択` で 1280×720 の単一フレーム PNG を開きます。
3. RESULT と `song_title`・`artist` のプレビューを選択した曲と照合し、`この曲へ登録` を押します。曲・入力方式を切り替えたときや、ライブの接続・サイズが変わったときは入力を取り込み直します。

入力はメモリに保持し、Python へ PNG バイト列を渡します。登録は M5b jacket reference catalog の既存 writer で両 field を一括反映します。新規・重複件数の受領後に Projection v7 を再読込し、Step 4 と Library の欠落曲数を更新します。Library は `すべての M7 状態`、`complete`、`M7 欠落あり` で絞り込めます。棚卸しが利用不能な場合は両画面で理由を確認できます。

### Step 5 リリース検証

`未収集`・`未レビュー`・`近似 M7 欠落` がすべて 0 のとき、`候補を生成して検証` を実行できます。残件がある場合は各カードから Step 2・3・4 に移動できます。入力を外部で変更した場合は、共通ヘッダーの `状態を再取得` を押してください。

`validate-bind-inputs`、`bind-master`、`release-pair` の結果を順に表示します。候補は `databases/jacket-catalog-release.next.sqlite` に生成します。同名ファイルがあるときは、`next-2.sqlite` から順に空いている名前を使います。3 段階と入力の再確認が成功すると、検証済み候補のパスと M4 master DB 版が表示されます。候補生成後に後続の検証が失敗した場合は、候補を未検証として保持します。入力更新後やアプリ再起動後は再検証が必要です。

GP対象曲に譜面が0件の曲がある場合は、入力検証で停止して該当件数・`song_id`・曲名を表示し、検証済み候補を確定しません。譜面情報を揃えてM4 master DBを再生成し、再検証してください。譜面情報が揃うまでの間も、Step 2「ジャケット収集」は先行できます。

### Library の登録ジャケット詳細と削除

Library で曲を選ぶと、その曲へ現在割り当てられている登録referenceの画像、状態、登録経路、登録日時を確認できます。登録内容画像のサムネイルをクリックすると、元画像を拡大表示して確認できます。対象曲と登録を確認して `登録ジャケットを削除` を確定すると、revision、保存状態、song IDをpreconditionとしてcurrent catalogのreference・候補・review historyを1 transactionで削除します。競合や古い表示からの削除は拒否します。

削除対象はcatalog内の登録情報だけです。元画像、観測artifact、checkpointは削除せず、正式個人スコアDBも変更しません。CLIでの同じ操作は次の形式です。

```powershell
python -m tools.vision_poc.jacket_reference_catalog delete-reference `
  --catalog databases\jacket-catalog.sqlite `
  --reference-id REFERENCE_ID `
  --expected-revision REVISION `
  --expected-status manual_confirmed `
  --expected-song-id SONG_ID
```

`候補report` は `data/jacket_catalog_collector/unresolved-candidate-evaluation/` へ `unresolved_candidates.csv/json/md` をatomic生成します。total/current unresolved/eligible/evaluated、候補分類、title/artist別statusとfailure reasonを集計します。expectedや人手確認がないrowを正解扱いせず、precisionを推測しません。

```powershell
python -m tools.vision_poc.jacket_catalog_review_projection `
  --master-db databases\ddrgp-master.sqlite `
  --catalog databases\jacket-catalog.sqlite `
  --artifact-root data\jacket_catalog_collector `
  --report-output-dir data\jacket_catalog_collector\unresolved-candidate-evaluation
```

collectorに旧catalogのmigration UI/serviceや自動fallbackはありません。current schemaとexact一致しない既存DBは副作用なしで拒否します。初回リリース前の旧v1からcurrent v1への移行が必要な場合は、collector外の`jacket_reference_catalog migrate-v1`を明示実行し、未作成のoutputへコピーしてください。collectorは既存local DB、artifact、checkpoint、source/crop画像を削除・上書き・repairしません。

## Window capture lifecycle

`ウィンドウを検索` で、process名が `ddr-konaste` かつclient領域が `1280x720` のウィンドウを候補一覧に表示します。候補を選び、`収集開始` を押すと、選択したウィンドウで capture を開始します。

保護された`ddr-konaste` windowでは`PrintWindow`が応答しないため、検出時のpreview取得を試行しません。capture開始後のWindows Graphics Captureでpreviewを取得します。

開始直前と各frame受領時にhandle、PID、process start、process名、title/class、client size、visible/minimized状態を再検査します。stale候補、handle再利用、resize、identity drift、最小化、対象終了では暗黙に別windowを選択・再開始せず、終了理由を表示します。二重開始を拒否し、停止・開始取消・window close・device loss・capture例外は冪等停止としてin-flight callbackをdrainしてからresourceを1回だけ解放します。collector終了時もactive sessionの停止完了を待ちます。

WGCのnative frame queueとimmutable PNG ring bufferは固定上限です。満杯時はframeをdropして `captured` / `dropped` を表示し、producerをUI描画やdisk I/Oで無制限にblockしません。latest preview、件数、開始時/現在size、resource状態は観測専用です。capture単独ではdiskへ保存せず、後述の明示採用だけが選択したsource/cropをlocal evidenceへ昇格します。

## Jacket observation session (M5c-3b)

capture開始前にmaster/catalogのprojectionを読み込み、選択windowのidentity、master version/source hash、catalog identity/schema/created-at、feature extractor、`m5c-capture-utc-clock-v1` frame clock、ROI/detector versionをsessionへ固定します。capture frameは1280x720基準の `(809,27,149,149)` ROIを実サイズへ線形scaleし、16x16 RGB feature、SHA-256 hash、mean absolute differenceを作ります。既定の安定判定は差分 `<=0.08`、連続3 frame、最小100msです。値は`m5c-song-select-jacket-roi-v2`と`m5-jacket-v2`を含むversion付きmanifestへ記録し、旧ROI/artifact/referenceをcurrent扱いへ混在させません。

同じcapture frameから、1280x720基準の`INFORMATION`見出し `(286,35,134,23)` と曲名行 `(286,64,504,25)` も観測します。各ROIを基準sizeへ正規化し、RGB各channel `>=170`かつchannel差`<=45`の白系文字をbinary maskへ変換します。見出しの白画素数100以上、見出し内の横方向の白帯の最大行長120以上、曲名行32 pixel以上を同時に満たした場合だけ表示ありとします。これは文字OCRではなく、`INFORMATION`パネル固有の画面形状を含めた視覚ゲートです。曲名行maskのSHA-256が連続3 frame・最小100ms一致した場合だけ安定と表示します。detector、ROI、feature方式はいずれもversion付きで診断表示します。

fresh sessionでは、stable jacketと同じcapture sequence/timestampのstable曲名行だけを組み合わせます。`m5c-jacket-title-composite-identity-v2`、jacket feature version/hash、title-line feature version/hashをこの順のUTF-8 NUL区切りbyte列にし、SHA-256 lower hexをlocal composite identityとします。ROI/extractor v2と同時にcomposite identityもv2へ分離するため、16x16 jacket feature hashが偶然旧cropと同じでもv1 referenceへ重複収束しません。旧v1 identityは既存catalogとidentity-set receiptのstrict検証対象として保持しますが、fresh observationには生成せず、current preflightの重複集合から除外します。title-line未表示・未安定、version不明、frame不一致ではidentityを作らず、明示保存を許可しません。難易度など曲名行ROI外だけの変更はidentityへ含めません。曲名行hashやcomposite identityをOCR文字列、master song/chart ID、catalog field、保存可否の自動判定としては扱いません。

`change_candidate`、`stable_candidate`、`duplicate_preview` は内部的には別状態です。session内で一度stableになったjacket feature hashは、別jacketを挟んで再出現しても既存候補として扱います。通常画面はこれらとtitle-line安定状態を `ジャケットを確認中`、`曲名行を確認中`、`新しいジャケットを検出`、`このジャケットは保存済み` などの操作案内へ変換します。通常は`このジャケットを保存`を明示的に押したときだけ、明示opt-in時はstable composite候補ごとに1回だけ自動で、`data/jacket_catalog_collector/<session-id>/observations/<observation-id>/` に `source.png`、`jacket-crop.png`、`observation.json` と checkpoint をstagingからatomic publishします。どちらもpublish前にcurrent checkpointとcurrent catalogの全review状態を含むcomposite identity集合を照合します。checkpointにあるidentityは既存receipt/retry経路へ留め、catalogだけにあるidentityは保存済み表示にしてartifact/checkpointを新規作成しません。照合後に別processが同じidentityを投入してもcatalogの一意制約と冪等ingestへ収束します。observation IDは従来どおりsession内の決定的なlower SHA-256 idempotency keyですが、fresh sessionでは同一jacketの別title-lineを共存させるためcomposite identityを入力にします。IDの形式とcatalog ingest APIは変更しません。publish前にcurrent master/catalog/extractorと各feature/composite identityを再検査し、失敗stagingは残しません。source/crop/hashの不一致、同一observation IDの異なるpayload、破損・旧version・identity drift checkpointは副作用なしで拒否します。

checkpointは最初の明示採用と同時に作成し、それ以前のframeをdiskへ書きません。fresh sessionは`m5c-observation-manifest-v2` / `m5c-observation-checkpoint-v2`を使い、jacket feature version/hash、title-line feature version/hash、composite identity version/hashを必須fieldとして保存します。unknown/missing/null/empty/非lower-hex、version不一致、canonical hash不一致、manifest/checkpoint driftを副作用なしで拒否します。以後は停止時にも、`session_id`、master/catalog/extractor/window/ROI/detector identity、session内stable jacket feature集合、最後のstable feature、処理frame/drop件数、採用済みobservation ID/source hash、catalog statusをatomic更新します。

開発者向け内部経路で既存session IDを指定すると、current projection・選択window・全artifact manifest/hashが一致するcompatible checkpointだけを再開します。artifact manifest/checkpointのv1/v2形式自体は変更せず、version混在やcatalog identity/schema/created-at driftを拒否します。current catalogへの投入はmanifest v2のjacket/title/composite identity一式を必須とし、全review status（`rejected`を含む）の同一identityを既存referenceへ収束させます。catalog failure後の保留は内部retryからcurrent writerへ明示再投入できます。

capture停止、resize、close、device loss、例外、取消ではsessionを停止し、停止後frameをdetector、artifact、catalogへ渡しません。source/crop/manifest/checkpointはこのcollectorのlocal dataだけで、`logs/`、通常stdout、Git、公開app、正式個人スコアDBへ出力しません。

## Current unresolved observation ingest (M5c-3c)

Pythonの`ingest`はcurrent catalog schema version 1、catalog identity/created-at、current master version/source hash、current feature extractor、artifact image hash、既知versionのjacket/title-line/composite identityとcanonical hash一致をstrictに検査します。新規rowは`source_capture_id=observation_id`、`song_id=NULL`、空title/artist、`review_status=unresolved`、`review_revision=0`、manual action/noteなし、candidate/historyなしで作成されます。

同一observation ID・同一canonical payloadは同じreference receiptを返し、異payload、空ID、空title/artist以外のstatus、欠損/改変artifact、driftはcatalog/checkpointを変更せず拒否します。別IDの同一image bytesは別referenceです。既にmanual reviewされたreferenceと同じobservation IDは、payloadが同じでもcurrent row/revision/historyを上書きせず衝突として拒否します。catalog mutation後のcheckpoint保存失敗は、次回retryでcatalog側の既存receiptを読み、checkpointだけを`ingested`へ収束させます。

## title/artist方式評価 (M5c-4)

`title/artist評価`は、collectorで明示採用済みのimmutable `observation.json` / `source.png` / `jacket-crop.png`だけを読むdeveloper-only評価入口です。current catalog schema version 1、current master version/source hash、catalog identity/created-at、current feature extractor、manifest/image hash、artifact root内相対pathをstrictに検査し、catalog、checkpoint、manual review revision/historyを変更しません。manifest v1/v2は各artifact契約として検査しますが、旧catalog schema identityへのfallbackは行いません。

期待値はGit管理外のlocal dataset JSONへ記述します。dataset自体、source/crop、reportは`data/`配下に置き、Gitへ追加しません。

```json
{
  "dataset_schema_version": "m5c-title-artist-evaluation-dataset-v1",
  "entries": [
    {
      "observation_manifest": "session-id/observations/observation-id/observation.json",
      "expected_title": "expected title or null",
      "expected_artist": "expected artist or null",
      "expected_song_id": "current master song id or null"
    }
  ]
}
```

UIまたは次の1コマンドで、追加Python packageを使わずlocal Tesseractの`autocontrast` / `white-threshold`方式を比較します。Tesseract未導入、非0終了、空、confidence不足は成功へ丸めません。

```powershell
python -m tools.vision_poc.title_artist_evaluation `
  --dataset data\jacket_catalog_collector\title-artist-dataset.json `
  --artifact-root data\jacket_catalog_collector `
  --master-db databases\ddrgp-master.sqlite `
  --catalog databases\jacket-catalog.sqlite `
  --output-dir data\jacket_catalog_collector\title-artist-evaluation
```

`title_artist_evaluation.csv/json/md`は同じ入力でbyte-stableに生成され、raw/normalized title/artist、field confidence/status/failure、M4のtitle-primary・artist tie-breakerによる候補と理由、expected coverageを記録します。expectedが両方ある行だけ`evaluated`、片方だけは`partially_evaluated`、両方ない行は`no_expected_values`で、後二者はaccuracy gateへ混入しません。

方式採用gateは、fixture gateに加えて実captureの`evaluated >= 30`、title/artist完全一致率95%以上、field confidence 0.90以上、auto-confirm候補precision 100%、既知誤自動確定0件です。条件、matching policy、threshold、OCR方式は変更しません。明示的な`収集を停止`では、完成済みDDR WORLD snapshotの32x32公式jacket画像をcurrent masterへ対応付けた公式feature masterをread-onlyで読み、既存のjacket gateをlive observationのauto-confirmへ接続します。jacketで解決しない行だけ、既存projectionが返す`exact_unique` / `alias_unique`の#53 auto-confirm対象を既存writerへ渡し、それ以外は従来の空title/artist・`unresolved` ingest/manual review経路へ残します。XLSXの再構築、jacket top3 routeやOCR方式の変更は行いません。評価reportや通常のingest/manual review/coverageからauto-confirmを暗黙起動することもありません。

## title/artist OCR診断比較 (M5c-6)

current unresolved artifactを、catalog/master/checkpointとstrict read-onlyで照合したうえで、同じsource captureへtitleの`psm=6/7`、artistの現行5倍・追加2倍相当10倍・追加3倍相当15倍、sharpen有無、`eng` / `jpn+eng`を比較できます。実行前に`--list-langs`と各available language構成のTSV contractを実行probeし、language不足は別languageへfallbackせず`m5c-title-artist-ocr-diagnostics-report-v1`内の`profile.available=false`と`unavailable_reason=tesseract_language_unavailable_v1:<lang>`へ固定します。TSV config欠損、非0終了、invalid outputは516件処理前にfail-fastします。

```powershell
python -m tools.vision_poc.title_artist_ocr_diagnostics `
  --artifact-root data\jacket_catalog_collector `
  --master-db databases\ddrgp-master.sqlite `
  --catalog databases\jacket-catalog.sqlite `
  --output-dir data\jacket_catalog_collector\title-artist-ocr-diagnostics
```

`ocr_diagnostics.csv/json/md`はfield status組合せ、confidence分布、OCR raw、M4 candidate結果をprofile/configuration別に保持します。`representative_contact_sheet.png`は現行M5c baseline（title `psm=7`、artist 5倍sharpen）のstatus/candidate reason組合せから決定的に代表を選び、source縮小、title ROI、artist ROIを並べます。全出力はlocal reportであり、truth、precision、方式採用、auto-confirm、catalog/manual review更新の根拠へ自動昇格しません。ROI座標、confidence gate、catalog schema、writerは変更しません。

## Scope boundary

このapp/project/testは `tools/jacket_catalog_collector/` と既存のdeveloper-only Python評価経路で完結し、`app/src/DDRGpScoreViewer` を参照しません。source image削除、artifact retention cleanup、ゲーム操作、公開app、正式保存workflow、正式個人スコアDBは実装しません。明示的な登録reference削除だけはcatalog row・候補・review historyを対象にし、元画像とartifactを保持します。title/artist評価reportはread-onlyのままで、auto-confirmは明示的な収集終了から既存jacket gate・projection・policy・writerへ接続する経路に限定します。
