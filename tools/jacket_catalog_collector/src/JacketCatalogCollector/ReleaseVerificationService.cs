using System.IO;
using System.Text.Json;

namespace JacketCatalogCollector;

public enum ReleaseVerificationState { NotRun, Running, Passed, Failed }

public sealed record ReleaseStageResult(
    string Command, ReleaseVerificationState State, int? ExitCode = null, string Detail = "")
{
    public string Status => State switch
    {
        ReleaseVerificationState.Running => "実行中",
        ReleaseVerificationState.Passed => "完了",
        ReleaseVerificationState.Failed => "失敗",
        _ => "待機",
    };

    public string DisplayDetail => ExitCode is int code ? $"終了コード {code} · {Detail}" : Detail;
    public bool HasDetail => DisplayDetail.Length > 0;
}

public sealed class ReleaseVerificationService(IProcessRunner runner, CollectorDatabasePaths paths)
{
    private const string ValidateInputs = "validate-bind-inputs";
    private const string BindMaster = "bind-master";
    private const string ReleasePair = "release-pair";
    private static readonly JsonDocumentOptions JsonOptions = new() { AllowDuplicateProperties = false };

    public static IEnumerable<ReleaseStageResult> WaitingStages() =>
        new[] { ValidateInputs, BindMaster, ReleasePair }
            .Select(command => new ReleaseStageResult(command, ReleaseVerificationState.NotRun));

    public string SelectCandidatePath()
    {
        var directory = Path.GetDirectoryName(paths.CatalogPath)!;
        var candidate = Path.Combine(directory, "jacket-catalog-release.next.sqlite");
        for (var number = 2; Path.Exists(candidate); number++)
        {
            candidate = Path.Combine(directory, $"jacket-catalog-release.next-{number}.sqlite");
        }
        return candidate;
    }

    public string DisplayPath(string path) =>
        Path.GetRelativePath(paths.RepositoryRoot, path).Replace(Path.DirectorySeparatorChar, '/');

    public async Task<ReleaseStageResult> RunAsync(
        string candidate, string masterVersion, Action<int, ReleaseStageResult> report,
        CancellationToken cancellationToken)
    {
        var source = DisplayPath(paths.CatalogPath);
        var output = DisplayPath(candidate);
        var stages = new (string Command, string[] Arguments)[]
        {
            (ValidateInputs, ["--source-catalog", source]),
            (BindMaster, ["--source-catalog", source, "--output-catalog", output]),
            (ReleasePair, ["--catalog", output]),
        };
        ReleaseStageResult result = new(ValidateInputs, ReleaseVerificationState.NotRun);
        for (var index = 0; index < stages.Length; index++)
        {
            var (command, arguments) = stages[index];
            report(index, new(command, ReleaseVerificationState.Running));
            int? exitCode = null;
            try
            {
                if (command == BindMaster && Path.Exists(candidate))
                {
                    throw new InvalidOperationException($"候補出力先が既に存在します。{output}");
                }
                var receipt = await runner.RunAsync(new ProcessRequest(
                    "python",
                    ["-X", "utf8", "-m", "tools.vision_poc.jacket_reference_catalog", command,
                        .. arguments, "--master-db", DisplayPath(paths.MasterPath)],
                    paths.RepositoryRoot), cancellationToken);
                exitCode = receipt.ExitCode;
                if (exitCode != 0)
                {
                    // The final stderr line is the Python CLI's error after any traceback.
                    var error = receipt.StandardError.TrimEnd();
                    var reason = error[(error.LastIndexOf('\n') + 1)..].Trim();
                    throw new InvalidOperationException(reason.Length == 0
                        ? "コマンドが失敗しました。"
                        : reason);
                }
                using var json = JsonDocument.Parse(receipt.StandardOutput, JsonOptions);
                var detail = ValidateReceipt(command, json.RootElement, candidate, masterVersion);
                result = new(command, ReleaseVerificationState.Passed, exitCode, detail);
            }
            catch (Exception exception)
            {
                var reason = exception switch
                {
                    JsonException => "契約 JSON が不正です。",
                    OperationCanceledException => "検証を取り消しました。",
                    _ => exception.Message,
                };
                result = new(command, ReleaseVerificationState.Failed, exitCode, reason);
            }
            report(index, result);
            if (result.State == ReleaseVerificationState.Failed)
            {
                break;
            }
        }
        return result;
    }

    private string ValidateReceipt(string command, JsonElement json, string output, string masterVersion)
    {
        Require(NonnegativeInteger(json, "catalog_schema_version") == 1, "catalog_schema_version");
        var expectedFieldCount = command == BindMaster ? 5 : 4;
        if (json.EnumerateObject().Count() != expectedFieldCount)
        {
            throw new InvalidOperationException("契約 JSON のフィールド構成が不正です。");
        }
        switch (command)
        {
            case ValidateInputs:
                Require(PathMatches(String(json, "source_catalog"), paths.CatalogPath), "source_catalog");
                var sourceVersion = String(json, "source_master_version");
                Require(String(json, "target_master_version") == masterVersion, "target_master_version");
                return $"元カタログ · {(sourceVersion.Length == 0 ? "未結合" : sourceVersion)} → {masterVersion}";
            case BindMaster:
                var source = String(json, "source_catalog");
                var destination = String(json, "output_catalog");
                Require(PathMatches(source, paths.CatalogPath), "source_catalog");
                Require(PathMatches(destination, output) && !PathMatches(destination, paths.CatalogPath),
                    "output_catalog");
                Require(String(json, "master_version") == masterVersion, "master_version");
                var count = NonnegativeInteger(json, "preserved_result_text_feature_count");
                return $"{DisplayPath(output)} · {masterVersion} · M7 result-text feature {count:N0} 件";
            case ReleasePair:
                Require(String(json, "catalog_identity") == "ddrgp-local-jacket-reference-catalog",
                    "catalog_identity");
                Require(String(json, "catalog_master_version") == masterVersion, "catalog_master_version");
                Require(String(json, "master_version") == masterVersion, "master_version");
                return $"{DisplayPath(output)} · {masterVersion}";
            default:
                throw new ArgumentOutOfRangeException(nameof(command));
        }
    }

    internal static bool PathMatches(string reported, string expected) =>
        Path.IsPathFullyQualified(reported)
        && string.Equals(Path.GetFullPath(reported), expected, StringComparison.OrdinalIgnoreCase);

    private static string String(JsonElement json, string name)
    {
        if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString()!;
        }
        throw InvalidField(name);
    }

    private static int NonnegativeInteger(JsonElement json, string name)
    {
        if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count) && count >= 0)
        {
            return count;
        }
        throw InvalidField(name);
    }

    private static void Require(bool matches, string name)
    {
        if (!matches)
        {
            throw InvalidField(name);
        }
    }

    private static InvalidOperationException InvalidField(string name) =>
        new($"契約 JSON の {name} が一致しないか、値が不正です。");
}
