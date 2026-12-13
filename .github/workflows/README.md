# GitHub Actions

`ci.yml`と`deploy-web.yml`は、`web/identity-api`の依存関係を`npm ci`でlockfileどおりにインストールし、peer dependencyの整合性も検証する。ローカル検証も[Web README](../../web/identity-api/README.md#local-validation)の同じ手順を使う。

## `deploy-web.yml`

公開Web applicationをmain merge後にproductionへ反映するworkflow。

- `web/identity-api/**`、`master/**`、`.github/web-master.json`、`pyproject.toml`、`uv.lock`またはworkflow自身がmainで更新された場合に実行する。
- `CLOUDFLARE_ACCOUNT_ID`と`CLOUDFLARE_API_TOKEN`をproduction environment secretから使用する。
- 型検査、Worker + local D1 test、React test、production buildを再実行する。
- 固定入力・export・identity・カテゴリのtestを実行し、`.github/web-master.json`の明示Release tagから既存`reference-set.json`とM4 master DBを取得する。manifestとDBのSHA-256、固定metadata、DB整合性、`master_version`を検査し、checkoutの`master.d1_export`で検索用別名・フレアカテゴリを含むSQLを出力する。SQLはcheckoutの実migrationを適用したメモリDBで検証する。
- 取得・検証・exportがすべて成功した後、additive D1 migration、shared master SQL投入、`ddrgp-scorelog` WorkerとStatic Assetsのdeployを順に実行する。各段階の失敗で後続を停止する。
- 本番Webの固定Release、content version、master versionは[`.github/web-master.json`](../web-master.json)を正本として参照する。[固定入力の検証・更新手順](../../master/README.md#本番webの固定入力)に従ってpinをreviewする。通常の`ci.yml`は維持する。
- 本番Workerの認証用secret・Google OAuth設定は[Web README](../../web/identity-api/README.md#本番worker--d1)を正本として確認する。既存配布版が参照する旧WorkerのAPIは、旧endpointを利用する配布版のサポート期間中維持する。

## M4 master DBの生成・配布

M4 master DBはローカルCLIまたはJacket Catalog Collectorで生成・検査する。配布時は検証済みのreference data setを同じGitHub Releaseに揃え、本番Webは上記の固定入力で指定したRelease資産を使用する。[ローカル生成・検査手順](../../master/README.md#usage)、[Release資産の準備手順](../../app/README.md#release-packageの生成と公開)を参照。
