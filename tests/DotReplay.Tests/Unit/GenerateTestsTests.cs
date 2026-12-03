using DotReplay.Tests.Infrastructure;
using Xunit;

namespace DotReplay.Tests.Unit;

/// <summary>The test generation stage alone (doc/use-cases/test_generation.md), on a prepared analysis output.</summary>
[Trait("Category", "Unit")]
public sealed class GenerateTestsTests : IDisposable
{
    readonly SessionDirectory session = new();

    public void Dispose() => session.Dispose();

    [Fact]
    public void CalculatorAnalysisOutput_GeneratesAllCombinations()
    {
        session.CopyExpected(Expected.Calculator, SessionDirectory.RunFile, SessionDirectory.TraceFile);

        var result = DotReplayCli.Run("generate-tests", "--run-dir", session.Path);

        Outcome.AssertSucceeded(result);
        Expected.Matches(session, Expected.Calculator, SessionDirectory.TestsFile);
        Expected.Matches(session, Expected.Calculator, SessionDirectory.RunFile);
        Assert.Empty(session.Read(SessionDirectory.ResultsFile)["results"]!.AsArray());
        Outcome.AssertManifest(session, Outcome.TestGeneration, "COMPLETE");
        Contract.AssertValid(session);
    }

    [Fact]
    public void NoAnalysisOutput_FailsWithMissingAnalysisOutput()
    {
        var result = DotReplayCli.Run("generate-tests", "--run-dir", session.Path);

        Outcome.AssertFailedWith(result, "MISSING_ANALYSIS_OUTPUT");
        Outcome.AssertManifest(session, Outcome.TestGeneration, "FAILED", "MISSING_ANALYSIS_OUTPUT");
        Assert.False(session.Has(SessionDirectory.TestsFile));
    }

    [Fact]
    public void FailureAfterAnEarlierTestSuite_RemovesItsTestsAndResults()
    {
        session.CopyExpected(Expected.Calculator, SessionDirectory.RunFile, SessionDirectory.TestsFile, SessionDirectory.ResultsFile);

        var result = DotReplayCli.Run("generate-tests", "--run-dir", session.Path);

        // R33: the earlier Test suite and its results go, and with them counts.tests (contract rule 7).
        Outcome.AssertFailedWith(result, "MISSING_ANALYSIS_OUTPUT");
        Outcome.AssertRunFailed(session, "MISSING_ANALYSIS_OUTPUT");
        Outcome.AssertManifest(session, Outcome.TestGeneration, "FAILED", "MISSING_ANALYSIS_OUTPUT");
        Assert.False(session.Has(SessionDirectory.TestsFile));
        Assert.False(session.Has(SessionDirectory.ResultsFile));
        Assert.Null(session.Read(SessionDirectory.RunFile)["counts"]?["tests"]);
        Contract.AssertValid(session);
    }

    [Fact]
    public void LimitThatIsNotPositive_FailsWithInvalidArgumentsAndWritesNothing()
    {
        session.CopyExpected(Expected.Calculator, SessionDirectory.RunFile, SessionDirectory.TraceFile);

        var result = DotReplayCli.Run("generate-tests", "--run-dir", session.Path, "--max-argument-combinations", "0");

        Outcome.AssertFailedWith(result, "INVALID_ARGUMENTS");
        Assert.Equal([SessionDirectory.RunFile, SessionDirectory.TraceFile], Directory.EnumerateFiles(session.Path).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void AnalysisOutputThatIsNotJson_FailsWithInvalidAnalysisOutput()
    {
        session.CopyExpected(Expected.Calculator, SessionDirectory.RunFile);
        session.Write(SessionDirectory.TraceFile, "{ \"schemaVersion\": 1, \"calls\": [");

        var result = DotReplayCli.Run("generate-tests", "--run-dir", session.Path);

        Outcome.AssertFailedWith(result, "INVALID_ANALYSIS_OUTPUT");
        Outcome.AssertRunFailed(session, "INVALID_ANALYSIS_OUTPUT");
        Outcome.AssertManifest(session, Outcome.TestGeneration, "FAILED", "INVALID_ANALYSIS_OUTPUT");
        Assert.False(session.Has(SessionDirectory.TestsFile));
    }
}
