# Gemini Decisions API 候補同定 PoC

`M5c developer-only collector` で取得した song-select observation を使い、`gemini-decision-1` で `M4 master DB` の候補曲を同定できるか評価します。`M5b jacket reference catalog` で `manual_confirmed` になった収集時 `unresolved` の observation を正解ラベルにします。評価結果はローカルのレポートに保存します。

## 手動実測

Python 3.13 と uv を用意し、リポジトリのルートで実行します。`decisions` extra に Gemini SDK、`vision` extra に画像処理と既存 OCR の依存が含まれます。比較には PATH 上の Tesseract を使います。OCR が使えない行は `engine_unavailable` または `ocr_failed` を記録し、Decisions API の評価は継続します。

```powershell
uv sync --locked --extra decisions --extra vision
$env:GEMINI_API_KEY = [System.Net.NetworkCredential]::new('', (Read-Host 'Gemini API key' -AsSecureString)).Password
$DecisionsOutput = "data/decisions-poc/issue-312-$(Get-Date -Format yyyyMMdd-HHmmss)"
uv run --no-sync python -X utf8 -m tools.decisions_poc `
  --master-db databases/ddrgp-master.sqlite `
  --catalog-db databases/jacket-catalog.sqlite `
  --session data/jacket_catalog_collector `
  --limit 40 --negative-count 10 --pool-size 100 `
  --output $DecisionsOutput
Remove-Item Env:GEMINI_API_KEY
Get-Content -Encoding UTF8 "$DecisionsOutput/report.md"
Get-Item "$DecisionsOutput/predictions.csv", "$DecisionsOutput/summary.json"
```

- 事前に入力 DB を更新するプロセスを終了してください。SQLite は `mode=ro&immutable=1` で開き、未処理の WAL やロールバックジャーナルを検知した場合は中止します。
- `--session` には展開済みセッション、`<session_id>.zip`、またはその両方が直下にある親ディレクトリを指定できます。ZIP はセッションの中身を直下に置いた形式と、先頭に `<session_id>/` を含む形式に対応し、メモリ内で読みます。個別のセッションを組み合わせる場合は `--session` を繰り返します。
- 入力順にセッションを読み、セッション内では observation パス順に上限件数まで選びます。manifest と画像ハッシュが合う `manual_confirmed` 行で、正解が現在の GP 対象曲に含まれるものを使います。画像を解決できない行は集計に記録します。ネガティブ件数を満たすだけの観測が必要です。
- 1 ケースにつき GP 対象曲を最大 254 曲まで候補にし、`NONE_OF_THE_ABOVE` を加えます。ネガティブケースの配置と正解以外の候補抽出は `--seed` で再現できます。指定を省略した場合は 312 を使います。
- HTTP 408・429・500・502・503・504 では、SDK が初回を含めて最大 5 回試行します。`--request-delay` は 2 回目以降の `choice`・`noul` の直前に待つ秒数で、既定は `0.0` です。HTTP 429 が続く場合は、次の実行に `--request-delay 2.0` を追加して送信間隔を広げてください。
- 手動 CLI を実行すると、title / artist ROI と jacket crop の画像、候補曲の ID・曲名・アーティストを Gemini Decisions API へ送信します。出力先には `data/` 配下の新規ディレクトリを指定してください。収集セッションへの出力は拒否します。

## レポートの読み方

- `predictions.csv` は observation ごとの正解・予測 ID、`choice` 上位 2 択と確率差、`confidence`、`noul` の Yes / No 確率、リクエスト別入力トークン数を記録します。`choice` が曲を選んだ場合だけ、同じ ROI を使う 2 回目のリクエストで `noul` を実行します。
- `summary.json` と `report.md` は正解を含むケースの Top-1 正解率、正解を除いたケースで曲を選んだ割合、しきい値ごとの件数を表示します。カバー率の分母は試行した全 observation で、カバー件数は 3 つのしきい値を通った曲候補数です。ネガティブケースでしきい値を通った曲も誤同定に含まれます。
- OCR 比較は既存の `tesseract-autocontrast-v1` と曲名・アーティストの候補判定を、同じ入力画像で実行します。比較精度は OCR を評価できた共通のポジティブケースで計算し、候補保留を分母に含めます。OCR の生テキストはレポートに含めません。
- 概算コストは入力 100 万トークンあたり $0.10、出力トークン 0、月 $10 の枠で算出します。SDK の試行後も API 例外、タイムアウト、不正応答があれば非 0 で終了し、該当行を `api_error` として部分レポートを出します。HTTP ステータスを取得できた場合は失敗理由に整数コードを添えます。部分レポートのコストは API から受け取れた入力トークン数に基づきます。

完了した実測で、正解を含むケースとネガティブケースの両方を確認します。誤同定 0 件のしきい値で得られるカバー率、同じサンプルでの OCR 精度、月間コストを比較してください。候補を出せるしきい値が得られたら、未使用のセッションでも同じしきい値で誤同定件数とカバー率を再確認し、`manual-review-drafts.v1.json` の下書き生成補助へ進むか判断します。

[Google Codelabs の Gemini Decisions API クイックスタート](https://codelabs.developers.google.com/getting-started-with-gemini-decisions-api?hl=en)
