# AGENTS.md

このリポジトリの全taskに適用する不変条件です。対象directoryのnested `AGENTS.md`を追加適用します。現在の明示的なユーザー指示はSkill guidanceより優先し、既に許可されたscope内の局所編集・非破壊検証は追加確認なしで進めます。

## Project Rules

- スクリーンショット、`samples/screenshots/metadata.csv`、PoC出力、解析ログ、実入力JSON、ローカルDB、一時作業物（`tmp/`）をGit管理しない。
- アプリ・ツールの固定生成物は既存仕様の `data/` または `logs/` 配下へ出力し、現役データ（`data/jacket_catalog_collector/`、`data/settings/`、`data/web-sync/`、`data/secrets/`、`data/production-deploy/` 等）の配下へ一時作業フォルダ（`.work/` 等）を混入させない。
- Issue・PR 単位の一時検証、使い捨てスクリプト、チェックアウト複製、一時ビルド・監査出力は `tmp/` 配下へ隔離し、タスク完了後に削除する。公開済みリリースの `data/releases/<version>/`・`data/release-build/<version>/` は GitHub Release 公開確認後に削除してよい。
- 既存の未コミット変更、ローカル素材、生成物を保護し、今回の変更へ混入させない。
- 画像解析PoCは軽量に保ち、まずローカルで再現できる1コマンド実行を優先する。
- 公開操作、CLI、永続化形式、ユーザー手順または判定契約を変えた場合だけ、関連docsを同期する。内部実装だけの変更ではdocs更新を必須にしない。
- 設計・Issue・PR・コード・ログで milestoneコード、field名、status名を扱うときは `docs/design/00_glossary.md` を正本とし、対象と工程を付けた正式呼称を使う。新しい工程名や内部コード名を追加した場合は、同じ変更で用語集へ追記する。一般ユーザー向け UI 表示への言い換えは「User-Facing Text Principles」に従う。

## User-Facing Text Principles

一般ユーザー向け画面（Windowsアプリ `app/src/DDRGpScoreViewer/` および公開Web `web/identity-api/`）に表示するすべての文言（ラベル、説明、状態表示、通知、ダイアログ、エラー、案内）は、次の原則に従う。developer-only ツール（`tools/jacket_catalog_collector/`、`tools/vision_poc/`）は対象外とする。

### 最上位原則：ユーザー行動ベース

すべての表示文言は、**「ユーザーが次にどう行動すればよいか」「何をしてよいか／してはいけないか」「判断に必要な前提は何か」**を起点に書く。システムの内部状態や実装処理の説明ではなく、ユーザーの行動・安心・誤操作防止に直結する情報だけを見せる。

### 4 つの表示原則

1. **自明な説明を繰り返さない（重複排除）**
   - 画面名・カード見出し・ボタン名・一覧内容から一目で分かる説明文やサブタイトルを重ねない。
   - 画面に実在しないボタン名や見出し名で案内しない（アプリと Web で同一操作の名称を一致させる）。
2. **内部実装を隠す（ユーザー語彙への変換）**
   - `docs/design/00_glossary.md` の内部正式呼称・工程名・スキーマ語彙（`master DB`、`score DB`、`reference DB`、`正式DB`、`既定path`、`jacket参照catalog`、`RESULT同定根拠`、`capture event`、`duplicate候補`、`frame`、`workflow`、`JSON`、`SQLite`、`schema incompatible`、`Player Data`、`worker`、`session`、`process` 等）を一般ユーザーの通常表示へ出さない。
   - 例外：ユーザーがファイル準備や設定確認で直接必要とする外部仕様（例：ファイル選択フィルタの `*.json` / `*.png`、リザルト画像の `1280×720`・`PNG`）は行動に必要な範囲で明示してよい。
3. **技術情報は隔離する（詳細・ログへの分離）**
   - ファイルパス、例外メッセージ（`exception.Message`）、診断コード（`AUTH_INVALID` 等）、`song_id` / `chart_id`、データバージョン等の技術情報は、通常表示へ直接出さない。
   - 障害調査や問い合わせに必要な技術情報は、折りたたみ詳細（`Expander`）または `ReleaseLog` 等のログへ分離する。
4. **警告は隠さない（データ保護・不可逆操作の明示）**
   - データ上書き・削除・アカウント失効・公開範囲・同期停止手順など、取り消せないリスクや誤操作でデータを損なう事項は省略せず、実行前に明示する。
   - 異常時に「何が残るか／何がまだ使えるか／何をしてはいけないか」（例：「PC内のスコア履歴は残ります」「ファイルの削除・再作成は行わないでください」）は、原則 1 の簡潔化を理由に削らない。

### 内部正式呼称（`docs/design/00_glossary.md`）と一般ユーザー表示名の使い分け

設計書・Issue・PR・コード・ログでは `docs/design/00_glossary.md` の正式呼称を維持し、一般ユーザー向け UI 表示では次の対応を基準に言い換える。

| 内部正式呼称（設計・コード・ログ） | 一般ユーザー向け UI 表示名 | 備考 |
| --- | --- | --- |
| `M4 master DB` / `master DB` / `reference DB` / `M5b jacket reference catalog` | `曲・譜面の情報`（または `楽曲データ`） | 複数 DB の内部構造をユーザーに見せない |
| `M8 formal personal score DB` / `score DB` / `正式DB` | `プレー記録`（または `PC内の記録`） | 「正式」は内部保存境界語彙のため省く |
| `live監視` / `監視開始・停止` / `連続キャプチャ` | `自動記録` / `自動記録を始める・止める` | メイン画面・トレイ・Web ガイドで統一 |
| `RESULT` / `RESULT同定根拠` / `confirmed_result` | `リザルト画面` / `リザルトを読み取っています` | 判定・照合の中間工程は表示しない |
| `対象window` / `process=ddr-konaste` | `DDR GRAND PRIX` / `ゲーム画面` | プロセス名や `window` 英字表記を出さない |
| `Web Player` / `Player` / `Player Data` | `アカウント` / `公開ページ` / `公開データ` | Web 404・空状態・確認画面でも `Player` を使わない |
| `Web Best同期` / `pending upsert` | `Webへの送信` / `未送信` | アプリ設定と Web 確認画面で語彙を揃える |
| `screenshot import` / `インポート` | `リザルト画像から記録する` / `画像の読み込み` | カード見出し・ダイアログ・完了通知を統一 |

### NG → OK 対照例

| 観点 | NG（システム起点・内部実装露出） | OK（ユーザー行動ベース） |
| --- | --- | --- |
| 起動時 | `既定のDBを確認しています` / `現在の環境に対応する既定pathのDBを検証して、履歴と自己ベストを表示します。` | `記録を読み込んでいます` |
| 保存通知 | `{0}件のプレーを正式DBへ保存しました。` | `{0}件のプレーを記録しました。` |
| 記録中表示 | `RESULTを確定しました。SCORE=...、RESULT同定根拠を確認します。` | `リザルトを読み取っています...` |
| 異常停止 | `master DBがschema incompatibleのため自動監視を開始しません。DBを修復または再配置してください。` | `曲・譜面の情報を読み込めないため、自動記録を始められません。アプリを再起動してください。` |
| 例外詳細 | `設定を保存できませんでした。{exception.Message}` | `設定を保存できませんでした。アプリを開き直して、もう一度お試しください。`（例外はログへ記録） |
| Web 空状態 | `このPlayerの自己ベストが同期されると、Player Dataに表示されます。` | `アプリから自己ベストが送信されると、ここに表示されます。` |
| Web 404 | `Playerが見つかりません` | `公開ページが見つかりません` |
| 保護警告（維持） | （簡潔化のために「ファイルを消さないでください」や「PC内履歴は残ります」を削除する） | `ファイルの削除・再作成は行わないでください。` / `PC内のスコア履歴は残ります。` をそのまま明示する |

## Implementation Proportionality

- 利用者、保存データ、障害時の実害に比例した必要十分な実装を選ぶ。商用サービス、複数組織運用、機密情報処理を前提とした設計を持ち込まない。
- 複数案がAcceptance criteriaを満たす場合は、既存コードと既存パターンの局所変更で済み、新規ファイル、型、状態、設定、依存関係が最も少ない案を優先する。
- Issueまたはnested `AGENTS.md`で要求されていないenterprise向けの堅牢性、将来拡張用の抽象化、汎用frameworkを追加しない。
- 親Issue、設計docs、nested `AGENTS.md`、Skillのchecklistは制約と確認観点であり、それ自体を追加実装や追加testのbacklogとして扱わない。変更していない責務をchecklistだけを理由にrefactorしない。
- 既存の安全機構は今回の目的に不要でも壊さない。簡略化や削除は明示scopeがある場合だけ行う。

## Contract And Safety

- 指定Issueの本文を実装契約とし、Scope、Non-scope、Acceptance criteria、Required testsに従う。親Issueの項目は子Issueが明示的に取り込んだ範囲だけ実装する。
- Issueは追跡・契約の正本、Goalはその契約内で目的と完了条件を満たす実行・反復の単位とする。工程・リスク判断は`ddrgp-implement-github-issue`を参照し、小さな修正へ専用Goalモードや多段計画を強制しない。
- Issue外の追加機能やrefactorを混入させない。別課題は別Issue候補として報告する。
- 正本の矛盾は推測で仕様を拡張せず、矛盾内容と採用した最小判断を報告する。契約を越える挙動・保存データの変更や、未許可の公開操作は人間判断を求める。
- repository既定CIを検証対象とする。未実施・失敗と残るリスクを報告し、対象PRの必須GitHub Actionsが成功してからmergeする。再実行だけで成功扱いにしない。
- 長期仕様は関連docsへ残す。ADRは複数componentまたは複数PRへ影響する、変更しにくい公開契約・永続化・データ保護・配布境界の確定decisionに限定する。
- 作業状態、受け入れ条件、追加の実装判断はIssueまたはPR上に残す。投稿・更新は許可範囲内で行う。

## Issue Execution Authorization

- ユーザーから指定Issueの実行を依頼された場合、明示的な制限がない限り、実装・検証、今回差分のcommit・通常push、PR作成、対象PR上の結果報告、Issue契約内のレビュー指摘修正・再レビュー依頼、最新headのレビューとCIの完了確認までを許可範囲に含める。既に許可された操作を工程ごとに再確認しない。ローカル作業のみ・追跡のみ・修正禁止など、現在の明示的な制限を優先する。
- レビュー修正・同種原因の調査は`ddrgp-github-review-fix`に従う。
- merge、release、force-push、本番DBへの操作、Issue契約外の変更は、この既定許可に含めない。

Issue作成・仕様固定は`ddrgp-issue-authoring`、指定Issueの実装・検証は`ddrgp-implement-github-issue`を使う。workflow詳細と参照資料は、そのtaskに必要なSkillを選択してから読む。
