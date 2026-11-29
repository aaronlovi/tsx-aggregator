using System.Collections.Generic;
using InnoAndLogic.Scoring.TestCases;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>
/// The shared scoring core's own cases (stocks-scoring-core, InnoAndLogic.Scoring.TestCases), run through the packaged
/// Aggregate and Evaluate from tsx's build (LLD 14.1, T1): proves the packages restore and run here.
/// </summary>
public class SharedScoringCoreSmokeTests {
    /// <summary>The number of shared cases in core v1.0.0; a later release may add more.</summary>
    private const int CasesInV100 = 102;

    public static IEnumerable<object[]> CaseIds() {
        foreach (ScoringTestCase testCase in TestCaseLoader.LoadAll())
            yield return new object[] { testCase.Id };
    }

    [Fact]
    public void LoadAll_WhenCalled_FindsAtLeastTheV100CasesWithUniqueIds() {
        IReadOnlyList<ScoringTestCase> cases = TestCaseLoader.LoadAll();

        Assert.True(cases.Count >= CasesInV100, $"{cases.Count} shared cases loaded, fewer than v1.0.0's {CasesInV100}");
        var ids = new HashSet<string>();
        foreach (ScoringTestCase testCase in cases)
            Assert.True(ids.Add(testCase.Id), $"duplicate case id {testCase.Id}");
    }

    [Theory]
    [MemberData(nameof(CaseIds))]
    public void Run_WhenGivenASharedCase_MatchesItsExpectations(string id) {
        TestCaseOutcome outcome = TestCaseRunner.Run(TestCaseLoader.Find(id));

        Assert.True(outcome.Passed, string.Join("; ", outcome.Mismatches));
    }
}
