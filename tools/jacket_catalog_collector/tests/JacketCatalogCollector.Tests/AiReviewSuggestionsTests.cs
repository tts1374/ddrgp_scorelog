using System.Text.Json;

namespace JacketCatalogCollector.Tests;

public sealed class AiReviewSuggestionsTests
{
    private const string GateRow = """
        {"observation_id":"observation-1","reference_id":"reference-1","revision":0,
         "status":"gate_passed","reason":null,
         "choice":[{"option_id":"song-1","probability":1},{"option_id":"NONE_OF_THE_ABOVE","probability":0.20}],
         "margin":0.80,"noul":0.80}
        """;

    [Fact]
    public void InclusiveThresholdsAcceptValidDocument()
    {
        var document = AiReviewSuggestions.Parse(Document(GateRow), Projection());
        Assert.True(Assert.Single(document.Rows).PassesGate);
    }

    [Theory]
    [InlineData("\"schema_version\":1", "\"schema_version\":2")]
    [InlineData("\"master_version\":\"master-v1\"", "\"master_version\":\"other\"")]
    [InlineData("\"master_source_hash\":\"abc123\"", "\"master_source_hash\":\"ABC123\"")]
    [InlineData("\"catalog_identity\":\"ddrgp-local-jacket-reference-catalog\"", "\"catalog_identity\":\"different\"")]
    [InlineData("\"catalog_created_at\":\"2026-07-14T00:00:00+00:00\"", "\"catalog_created_at\":\"2026-07-14T00:00:00Z\"")]
    [InlineData("\"model\":\"gemini-decision-1\"", "\"model\":\" \"")]
    [InlineData("\"revision\":0", "\"revision\":-1")]
    [InlineData("\"revision\":0", "\"revision\":0,\"revision\":0")]
    [InlineData("\"reason\":null,", "")]
    [InlineData("\"reason\":null", "\"reason\":\"unknown\"")]
    [InlineData("\"reason\":null", "\"reason\":null,\"unexpected\":true")]
    [InlineData("\"noul\":0.80", "\"noul\":0.799999")]
    [InlineData("\"margin\":0.80", "\"margin\":0.81")]
    [InlineData("\"probability\":1", "\"probability\":1e1000")]
    public void RejectsUnknownGenerationShapeOrInconsistentGate(string before, string after)
    {
        var json = Document(GateRow).Replace(before, after, StringComparison.Ordinal);
        Assert.Throws<JsonException>(() => AiReviewSuggestions.Parse(json, Projection()));
    }

    [Fact]
    public void RejectsDuplicateObservationIds()
    {
        Assert.Throws<JsonException>(() =>
            AiReviewSuggestions.Parse(Document($"{GateRow},{GateRow}"), Projection()));
    }

    [Theory]
    [InlineData(0, "not-json", typeof(JsonException))]
    [InlineData(1, "", typeof(InvalidOperationException))]
    public async Task RejectsFailedProcessOrInvalidStdoutWithoutExposingStderr(
        int exitCode, string output, Type exceptionType)
    {
        var paths = CollectorDatabasePaths.FromRepositoryRoot(Path.GetTempPath());
        var runner = new Runner(new ProcessResult(exitCode, output, "private-value"));
        var service = new AiReviewSuggestions(paths.RepositoryRoot, paths.RepositoryRoot, runner);
        var error = await Record.ExceptionAsync(
            () => service.EvaluateAsync(Projection(), paths, CancellationToken.None));
        Assert.IsType(exceptionType, error);
        Assert.DoesNotContain("private-value", error!.Message);
    }

    private static ReviewProjection Projection() => new ProjectionJsonLoader().Load(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "current.json")));

    private static string Document(string rows) => $$"""
        {"schema_version":1,"model":"gemini-decision-1","master_version":"master-v1",
         "master_source_hash":"abc123","catalog_identity":"ddrgp-local-jacket-reference-catalog",
         "catalog_created_at":"2026-07-14T00:00:00+00:00","rows":[{{rows}}]}
        """;

    private sealed class Runner(ProcessResult result) : IProcessRunner
    {
        public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(result);
    }
}
