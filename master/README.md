# マスタDB生成

未登録 presentation は DDR WORLD 全ページ取得より前に全件検出し、DB を生成せず非 0 終了します。
`python -X utf8 -m master --unregistered-report tmp/unregistered.json` で曲情報、公式 `mlist.html` の枠（GP / アーケード / EXTRA STAGE / FINAL STAGE / 未掲載）、GP 対象、類似既存曲と推奨ヒントを JSON に出力できます。
通常は DDR GP Master Studio の Step 1「曲情報を更新」で各行を確認し、明示ボタンで登録して続行します。

CLI で登録する場合は、次の配列を UTF-8 JSON として保存し、`python -X utf8 -m master.identity_registry register --input tmp/decisions.json` を実行します。
`--registry <path>` で検証用登録簿を指定できます。

```json
[
  {"title": "確認した曲名", "artist": "アーティスト", "candidate_song_id": "song_0123456789abcdef", "mode": "new"},
  {"title": "確認した別表記", "artist": "アーティスト", "candidate_song_id": "song_fedcba9876543210", "mode": "alias", "target_song_id": "song_0000000000000001"}
]
```

上記 ID は形式例です。`candidate_song_id` はレポートの値を使用し、alias の `target_song_id` は既存登録簿から選びます。
全件の検証後、`song_id` 昇順・UTF-8/LF・indent=2・末尾改行で原子的に追記します。不正な mode / ID / JSON、重複 presentation、存在しない紐付け先がある場合は全件無変更で失敗します。
登録後にマスタ生成を再実行し、`master/song_identity_registry.json` は必要に応じて Git コミットしてください。

BEMANIWiki の DanceDanceRevolution GRAND PRIX 全曲リスト／新曲リスト、公式収録曲一覧、DDR WORLD公式楽曲一覧を取得し、SQLiteのM4 master DBをローカルで生成します。公式ページの曲名・アーティストを正本にし、譜面レベルはDDR WORLD公式を優先し、BEMANIWikiを補完情報として扱います。

## Source

譜面情報の取得元は以下です。

```text
https://bemaniwiki.com/index.php?DanceDanceRevolution+GRAND+PRIX/%E5%85%A8%E6%9B%B2%E3%83%AA%E3%82%B9%E3%83%88
```

新曲リストにしかない曲のレベル取得元:

```text
https://bemaniwiki.com/?DanceDanceRevolution+GRAND+PRIX/%E6%96%B0%E6%9B%B2%E3%83%AA%E3%82%B9%E3%83%88
```

公式の曲名・アーティスト取得元:

```text
https://p.eagate.573.jp/game/eacddr/konaddr/info/mlist.html
```

公式の譜面レベル取得元（`filter=7&filtertype=0&playmode=2` を固定）:

```text
https://p.eagate.573.jp/game/ddr/ddrworld/music/index.html?filter=7&filtertype=0&playmode=2
```

DDR WORLD公式楽曲一覧は、#193で固定された単一並列なし・自動retryなし・空ページ終端のsnapshot契約で全ページを取得します。`--ddrworld-input` を指定すると、その契約で完了したsnapshot directoryを入力できます。既定の直接生成では同じページ取得をメモリ上で行い、取得HTMLやsnapshotをリポジトリへ保存しません。

M4のDDR WORLD parserは、snapshot pageの現行`table.table-ui`とlegacy`table#data_tbl`の両方を受理します。legacy形式は`td.difficult`のSP/DP 9セル、現行形式はSP/DPのdifficulty containerを必須とし、両形式とも各セルの空値・非整数・欠落・重複を譜面なしとして黙って通さず、生成を失敗させます。有効な公式levelは1〜19の1〜2桁の数字だけで、譜面なしは公式表記の`-`だけを許可します。

公式のアーティスト欄が空の場合は空のまま保存します。Wiki側のアーティストや版権元名へのフォールバックは行いません。全曲リストと新曲リストの譜面行は同じ曲へ統合し、Song Identity Registryに固定した既存`song_id`を維持します。

### 確認済みCHALLENGE欠落の局所補正

通常の譜面表にCHALLENGEがない場合に、プレー可能と確認済みの48曲についてSP/DP計96譜面を生成時に局所補正します。レベルと確認元は、2026-07-25取得のDDR WORLD楽曲一覧snapshotで確認した25曲50譜面、2026-08-09取得のBEMANIWiki楽曲パック一覧で確認した9曲18譜面、2026-10-25取得の[BEMANIWiki WORLD旧曲リスト](https://bemaniwiki.com/?DanceDanceRevolution+WORLD/%E6%97%A7%E6%9B%B2%E3%83%AA%E3%82%B9%E3%83%88)で確認した3曲6譜面、2026-10-29取得の[BEMANIWiki楽曲パック一覧](https://bemaniwiki.com/?DanceDanceRevolution+GRAND+PRIX/%E6%A5%BD%E6%9B%B2%E3%83%91%E3%83%83%E3%82%AF)で確認したグランプリ譜面パック vol.8の10曲20譜面、2026-12-24に[公式GP収録曲一覧](https://p.eagate.573.jp/game/eacddr/konaddr/info/mlist.html#mpack76)と実機で確認したBEMANI SELECTION楽曲パック vol.6特典の「STOMP!!」SP/DP 17/17（1曲2譜面）です。WORLD旧曲リストから補正する3曲は「華爛漫 -Flowers-」SP/DP 14、「BE LOVIN」SP/DP 15、「PARANOIA EVOLUTION」SP/DP 18です。

vol.8の確認値は「Bloody Tears(IIDX EDITION)」16/16、「CaptivAte～誓い～」15/15、「DROP THE BOMB」14/14、「FIRE」16/16、「GENOM SCREAMS」15/16、「La Bamba」13/13、「rainbow flyer」16/16、「Saturday Night Love」12/12、「THE SHINING POLARIS」12/12、「Votum stellarum -forest #25 DDR RMX-」17/17（SP/DP）です。対象曲は[公式GP収録曲一覧](https://p.eagate.573.jp/game/eacddr/konaddr/info/mlist.html#chart_pack)と照合しています。

補正は同じ `song_id + play_style + CHALLENGE` の譜面がない場合だけ追加します。譜面情報の優先順位はDDR WORLD公式、BEMANIWiki、確認済みCHALLENGE補正の順です。公式に同じCHALLENGE譜面があれば公式レベルを採用し、公式にない譜面ではWiki由来または確認済み補正を維持します。確認値と異なるWiki既存譜面がある場合は生成を失敗させます。追加chartの `notes` には確認元URLと取得日を保持し、`master_metadata` の `confirmed_challenge_supplement_json` でchart ID、song ID、曲名、SP/DP、レベル、確認元URL、取得日を譜面単位で追跡します。manifest件数とhashは `confirmed_challenge_chart_count` / `confirmed_challenge_supplement_hash` に記録し、`master.inspect` で実chart、notes、manifest、hashの整合を検査します。

対象ページには、`分類 / 曲名 / アーティスト / 出典 / BPM / MV/St / SINGLE / DOUBLE` の2段ヘッダを持つ楽曲リスト表が複数あります。パーサはこの表だけを対象にし、セル結合されたバージョン見出しと譜面レベル列を展開します。

譜面レベルは raw 表記を `raw_level` に保持しつつ、整数 `level` は最初に現れる数字列から取得します。これにより `10(旧9)`、`10;`、`[SA] 12` のような注記付き表記で数字を連結しません。`[SA]` などショックアローを示す表記は `shock_arrow` に反映します。

曲名やartistなどの表セルにある脚注リンクは、リンク本文が `*2` のような脚注番号だけの場合、または `#BPM` を参照する `※` の注記リンクの場合にマスタ本文から除外します。曲名本文に含まれる `neko*neko` のようなアスタリスクや、本文中の `※` は残します。

公式収録曲一覧の `グランプリプレー` 列に `〇` がある曲だけを、通常のM5候補として扱います。マスタDBには対象外曲も保持しますが、`songs.grand_prix_play_available` で候補から除外できます。公式リストとWiki譜面表の突合状態は `official_availability_match` に残します。

公式の `グランプリプレー` 列に `〇` がある行がWiki側に存在しない場合も、公式の曲名・アーティスト・プレー可否だけで `songs` に追加し、`official_availability_match=official_only` とします。譜面が未収録でもM4 master DBを生成してジャケット収集を先行できます。リリース時は `validate-bind-inputs` と `release-pair` が譜面0件のGP対象曲を検出すると、件数・`song_id`・曲名を表示して停止します。

公式リストへ突合できた曲は、曲名/アーティスト名を公式表記へ寄せます。Wiki側に `RËVOLUTIФN` / `TËЯRA`、公式側に `RЁVOLUTIФN` / `TЁЯRA` のような表記差がある場合は、alias正規化で `alias_title_artist` として突合し、公式表記を `songs.title` / `songs.artist` に保存します。差分のあるWiki表記は `song_aliases` に `wiki_source` として保存し、ローカルmetadataや旧表記からの解決補助に使えます。

`創聖のアクエリオン` は、公式表記とWikiの `創世のアクエリオン` / `(AKINO)` が別々のIDで登録済みです。公式側が `official_only` の場合はGP対象外のWiki側から有効な譜面とバージョンなどを引き継ぎ、確定ジャケットが参照する公式側のIDでプレーを記録できるようにします。Wiki側の譜面は、既存記録を参照できるように旧IDのまま `is_removed=1` としてD1にも反映し、現役譜面の一覧・進捗では公式側だけを数えます。

### DDR WORLD公式譜面の統合

譜面の一意キーは `song_id + play_style + difficulty` です。まず公式収録曲一覧の `grand_prix_play_available=true` でGP対象曲の境界を確定し、その境界内でDDR WORLD公式のSP/DP・難易度・レベルを統合します。Wikiに同じ譜面があれば公式レベルへ置き換え、公式にだけある譜面はGP対象曲に限って追加します。DDR WORLDにだけ存在する曲は、公式楽曲一覧だけを根拠にGP対象曲へ昇格しません。

対応付けでは、まず全エントリについて曲名+アーティストの一意一致（既存aliasを含む）を確定します。曲名だけの候補がすべて対応済みの場合に限り、その曲名一致を未一致として扱います。対応済みの公式収録曲一覧の行と、対応済みマスタ曲の曲名+アーティスト（既存aliasを含む）に正規化一致する行は、別エントリの曲名だけのGP対象根拠から除きます。reportの各行は、`official_override`、`official_only`、`wiki_only`、`supplement_only`、`excluded_non_gp`、`world_only_outside_gp`、`unmatchable_gp_candidate`、`ambiguous_gp_candidate`のいずれか1つへ分類します。

DDR WORLDに存在しても既存のプレー可否判定元とBEMANIWikiのどちらからもGP対象と確認できない譜面は、`world_only_outside_gp`としてmasterへ追加しません。既知の曲へ一意対応でき、既存判定でGP対象外の譜面は`excluded_non_gp`として公式値を統合しません。どちらも理由付きの正常な除外です。

GP対象候補の対応候補が0件なら`unmatchable_gp_candidate`、複数件なら`ambiguous_gp_candidate`として推測で統合しません。この2 statusは0件必須で、1件以上あるDBは`master.inspect`が検証を失敗させます。`level_changed`と`level_unchanged`は`official_override`の内訳としてreportに保存します。

## Usage

生成にはローカルCLIの `python -X utf8 -m master` またはJacket Catalog Collectorの `曲情報を更新` を使います。Collectorも同じ生成・検査CLIを使用します。[Collectorの操作手順](../tools/jacket_catalog_collector/README.md#新曲追加の標準運用)を参照してください。

### AC収録歴を含む通常のマスタ更新

1. 新曲・新表記を既存のSong Identity Registryへ登録した後、DDR GRAND PRIXフォルダの曲版についてAC初収録歴を追加確認する。既存ACフォルダの曲は従来のバージョン分類を使用し、GP対象全曲の再調査は行わない。現在のAC一覧だけでは過去の削除曲を判断できないため、[削除曲・CS→AC未収録曲リスト](https://bemaniwiki.com/?DanceDanceRevolution+WORLD/%E5%89%8A%E9%99%A4%E6%9B%B2%E3%83%AA%E3%82%B9%E3%83%88)等の過去作資料も確認する。曲名だけで原曲・カバー・音源変更版を対応付けない。GP収録カテゴリへの掲載だけでは専用曲と判断せず、曲別の音源・収録履歴やGP専用曲の明記を照合する。他BEMANI機種のAC収録歴はDDR AC収録歴として扱わない。
2. ACフォルダが既存GPリストにある曲は、その初収録バージョンを使用する。GPバージョン、空欄、配信日表示の曲や例外は `master/ac_history.json` に既存song ID・canonical title/artist・根拠URL・確認日・理由を登録する。`classified` は `ac_version` 必須、`confirmed_no_ac` はその曲版のAC収録歴なし確認済み、`unresolved` は資料不足・対応不明。後二者の `ac_version` は空文字とする。未登録曲も理由付きの未解決へ出力される。更新時にはGPフォルダ内の既存の未解決・AC収録歴なし確認済みも最新資料で再確認し、AC収録が確認できた曲版は同じIDの分類を更新する。ACフォルダと以前のAC収録歴なし確認が矛盾する場合も未解決として再確認する。
3. 未作成の候補pathで既存の生成コマンドを実行する。ローカルCLIとJacket Catalog Collectorは既定で同じ確認済みJSONを読み込む。`--ac-history <path>` で評価用の確認済みJSONを指定できる。欠損・不正JSON・不正バージョン・重複ID・取得失敗は生成失敗となる。
4. `master.inspect <候補DB> --previous-master <現行DB> --summary <新規summary>` で検査する。`ac_history` は共有用の全曲分類、`gp_folder_ac_history` は追加調査対象のGPフォルダ曲、`added_song_ac_history` は現行DBにない追加曲の分類・対象外・未解決・根拠を示す。`added_gp_song_count` は候補DBでGP対象となった曲のうち、現行DBのGP対象に含まれない曲数を示す。初回は `--previous-master` を省略し、`gp_folder_ac_history` を確認する。取得元で表示バージョンが空欄・配信日となる既知のGP新曲も追加調査一覧へ含め、表示バージョン自体は維持する。未解決は正常な分類保留であり、根拠を補って再生成するまで集計に含めない。
5. 候補DBから `master.d1_export` を実行し、評価用Web DBへ既存migration（`0009_song_flare_category.sql` を含む）と共有SQLを適用する。アプリの候補マスタ再読込・Web取得で、同じ有効な評価用FLARE実績のカテゴリ・合計とGP表示バージョンを確認する。正式個人スコアDBやcatalogを上書きしない。

分類は `song_ac_history` に保存し、AC初収録1st〜X3はCLASSIC、2013〜AはWHITE、A20〜WORLDはGOLDとする。GP対象外は `excluded_non_gp` でカテゴリを付けない。表示用 `songs.version`、`source_version`、song/chart ID、譜面削除判定を変更しない。確認日を含む分類manifest全体とhashを検査し、自動master versionには確認日を除いた分類内容を含める。確認済み分類だけの更新でも既存の参照データ更新経路で再読込できる。

GP用のFLARE SKILLは現在GPでプレー可能な過去AC曲を含む保存済み実績から算出し、現行マスタの譜面レベルと既存集計ルールを使う。個人スコアのplayを変更しない。[判断理由](../docs/adr/0013-song-ac-history-reference-data.md)を参照。

ローカルHTML snapshotから生成:

```powershell
python -X utf8 -m master --input data\master\source.html --output data\master\ddrgp-master.sqlite
```

現在の取得元URLから直接取得して生成:

```powershell
python -X utf8 -m master --output data\master\ddrgp-master.sqlite
```

ローカル公式収録曲一覧snapshotを使う場合:

```powershell
python -X utf8 -m master --input data\master\source.html --official-input data\master\official-mlist.html --output data\master\ddrgp-master.sqlite
```

新曲リストのsnapshotもローカル入力にする場合:

```powershell
python -X utf8 -m master --input data\master\source.html --new-song-input data\master\new-song-list.html --official-input data\master\official-mlist.html --output data\master\ddrgp-master.sqlite
```

完了済みDDR WORLD snapshotを明示入力する場合:

```powershell
python -X utf8 -m master --input data\master\source.html --new-song-input data\master\new-song-list.html --official-input data\master\official-mlist.html --ddrworld-input data\ddrworld_music_snapshot\<snapshot-id> --output data\master\ddrgp-master.sqlite
```

生成DBを検査し、summaryとDDR WORLD譜面差分reportを出力します。

```powershell
python -X utf8 -m master.inspect data\master\ddrgp-master.sqlite --summary data\master\master-summary.json --merge-report data\master\ddrworld-merge-report.json
```

Web D1で同じsong/chart identityを参照するshared master SQLを出力:

```powershell
python -X utf8 -m master.d1_export --master-db data\master\ddrgp-master.sqlite --output data\master\ddrgp-web-master.sql
```

このSQLにはcanonical曲名の検索keyに加え、master DBの`song_aliases`と`master/title_search_aliases.json`の確認済み曲名別表記を含めます。D1へ適用する前に検索用別名tableのmigrationを適用してください。

投入は差分更新です。既存曲・譜面は値が異なる行だけ更新し、検索別名は追加分だけ挿入・不要分だけ削除します。同じ内容の再投入では共有マスタのデータ行を書き換えません。`master_version`が同じでも検索別名等の差分は反映し、既存曲・譜面のIDと参照先の自己ベストを保持します。D1のRows writtenにはインデックス等の書き込みも含まれ、日次枠は通常の同期・dev・migration等と共用するため、差分更新だけでアカウント全体の100k以内を保証するものではありません。

通常生成は`master/song_identity_registry.json`を読み、既存配布masterからfreezeしたcanonical表記とalias表記を既存`song_id`へ解決します。未登録の新曲・新表記は推測採番せず候補を表示して失敗するため、review後にregistryへ追加してください。bootstrap CLIは既存配布masterからregistryを初期作成・監査するときだけ使用します。

生成DB、取得元snapshot、解析ログはGit管理しません。ローカル生成物は原則 `data/` 配下に置きます。

### 生成DBの検査

`master.inspect` は、必須metadataキー、`songs` / `charts` の実件数、確認済みCHALLENGE補正manifestとchartの対応、`source_snapshots` がWikiのみなら1件、公式込みなら2件、新曲リスト込みなら3件、DDR WORLD公式譜面込みなら4件であること、各source hashとsource URLがmetadataとsnapshotで一致すること、chart ID重複・曲+style+difficulty重複・外部キー違反がないこと、DDR WORLD差分reportの全行がstatus contractへ一意に分類されて件数と一致すること、最終レベルが一致すること、Stop対象statusが0件であることを検査します。`master-summary.json` にはテーブル件数、補正chart件数とhash、snapshot件数、各source hash、snapshot側のsource URL、parser version、公式プレー可否の突合件数、DDR WORLD差分件数を出力します。

## 本番Webの固定入力

`.github/web-master.json`は明示Release tagのasset URL、manifestのSHA-256、既存`reference-set.json`のmetadata・checksumを固定します。本番Webが参照するRelease、content version、master versionはこのpinを正本とします。DB・画像はGitへ追加せず、pinだけをreviewします。

未作成の`data/`出力先を指定すると、manifest取得・checksum・固定metadata検査、master取得・checksum・整合性・既存`master.inspect`検査、現在の`master.d1_export`、実migrationを適用したメモリDBでのSQL検証を1コマンドで実行できます。

```powershell
uv run python -X utf8 -m master.web_input --pin .github/web-master.json --output-dir data/web-master-evaluation-<id>
```

出力は`reference-set.json`、`ddrgp-master.sqlite`、`master-summary.json`、`ddrgp-web-master.sql`です。既存directoryは拒否し、再試行は新しいdirectoryで行います。Webデプロイではmasterとmanifestだけを取得し、固定した検証済みsetのmasterを使用します。旧masterにAC収録歴がない場合は既存のバージョン・GP可否によるカテゴリ算出を維持し、checkoutから新曲情報やAC収録歴を補完しません。曲名検索用別名はcheckoutの確認済み別名を含みます。

固定対象を更新する手順:

1. #227の新曲準備として、Song Identity Registry・曲情報、jacket収集・確定、候補M4 master DBとM5b jacket reference catalogの整合、代表RESULTの実機確認を完了する。既存DB・collector source・素材を保護し、未作成の候補pathで検証する。
2. 既存のreference data set手順で同じversionのmaster/catalogとmanifestを検証し、別途許可されたRelease公開で3 assetを揃える。公開済みassetは差し替えず、新しい明示tagを使う。
3. 候補pinへasset URL・manifest checksum・manifestの7 fieldを転記し、上のコマンドを`--pin <候補pin>`で実行する。実migrationとSQLを未作成のローカル評価用D1へ適用し、Webから曲・譜面ID、`master_version`、検索用別名・カテゴリを確認する。
4. `.github/web-master.json`の更新PRに、取得元、version、checksum、master/catalog・代表RESULT・Web評価の検証記録と未実施項目を残す。review後のmain反映で本番workflowがその固定入力を使用する。

本番適用は固定入力検証 → SQL出力・検証 → additive migration → import → deployの順で、失敗時は後続を停止します。remote操作を含む手順は[Web README](../web/identity-api/README.md#本番worker--d1)を参照してください。

## Tables

- `songs`: 楽曲単位。曲名、アーティスト、分類バージョン、出典、BPM、MV/St、分類記号、公式フリープレー可否、公式グランプリプレー可否を保持する。
- `charts`: 譜面単位。`song_id`、`play_style`、`difficulty`、`level`、元レベル表記、限定/削除候補フラグを保持する。
- `song_aliases`: 公式表記へ寄せた際のWiki由来表記差を保持する。
- `master_metadata`: `master_version`、Wiki全曲リスト／新曲リスト／公式リスト／DDR WORLD公式楽曲一覧のsource URL・hash、DDR WORLD snapshot ID・取得ページ数・曲数・譜面数・差分report、確認済みCHALLENGE補正manifest・hash・件数、`generated_at`、`generator_version`、件数を保持する。
- `source_snapshots`: 取得元URL、取得時刻、HTMLまたはDDR WORLD全ページ連結本文のhash、parser version、本文を保持する。

自動生成時の `master_version` は、存在する入力snapshotのhashを `primary` → `new-song` → `official` → `ddrworld` の固定順序と種別ラベルで並べ、確認済みCHALLENGE補正manifestのhashと、各行の `checked_on` を除いたAC収録歴manifestのhashを続けて計算する。`創聖のアクエリオン` の譜面を補完した場合は、補完元のWiki側の曲IDも含める。取得日・確認日だけの変更ではversionを変更しない。検査用の `ac_history_json` / `ac_history_hash` は確認日も含む完全なmanifestを保持する。CLIで `--master-version` を指定した場合は、その明示値を使用する。

## Current Boundaries

- マスタDB生成と公式canonical／プレー可否付与までを扱い、ファジーマッチ、候補スコア、一意照合は別責務に残します。
- BEMANIWikiとDDR WORLD公式楽曲一覧の表構造は変わり得るため、本番取得前にfixtureと実HTMLの両方で件数・ヘッダ検出を確認します。
- 脚注リンクは曲名本文に混ぜず、本文としてのアスタリスクは残します。
- `song_id` はSong Identity Registryで既存互換IDへ固定し、`chart_id`は固定済み`song_id + play_style + difficulty`から既存`stable_identity_id_v1` contractで生成します。canonical修正ではIDを変えません。
- 同じ曲名・同じアーティストは同じ `song_id` として扱います。同一 `chart_id` の譜面行が食い違う場合は、静かな上書きではなく生成失敗として扱います。
