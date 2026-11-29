using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FluentAssertions;
using tsx_aggregator.models;
using tsx_ops;
using tsx_ops.Commands;
using tsx_ops.Snapshots;

namespace tsx_aggregator.tests;

public class TsxOpsSnapshotTests {
    private static readonly SnapshotInstrument Instrument = new(
        InstrumentId: 42,
        Exchange: "TSX",
        CompanySymbol: "ABC",
        CompanyName: "Abc, \"The\" Corp",
        InstrumentSymbol: "ABC",
        InstrumentName: "Abc Corp",
        PricePerShare: 10M,
        NumShares: 100_000_000,
        NumAnnualCashFlowReports: 5,
        Sector: null,
        Industry: null);

    [Fact]
    public void Csv_RoundTripsQuotesCommasAndEmptyFields() {
        string[] fields = ["plain", "with, comma", "with \"quotes\"", "", "line\nbreak"];
        string line = Csv.FormatLine(fields) + "\n" + Csv.FormatLine(["a", "b", "c", "d", "e"]) + "\n";

        List<string[]> rows = Csv.ReadAll(new StringReader(line));

        _ = rows.Should().HaveCount(2);
        _ = rows[0].Should().Equal(fields);
        _ = rows[1].Should().Equal("a", "b", "c", "d", "e");
    }

    [Fact]
    public void Snapshot_WriteThenRead_PreservesRows() {
        Snapshot original = SnapshotBuilder.FromProcessed([Instrument], new Dictionary<long, string>(), TsxOpsSnapshotScoringTests.Scoring());
        var writer = new StringWriter();
        original.Write(writer);

        Snapshot read = Snapshot.Read(new StringReader(writer.ToString()));

        _ = read.Columns.Should().Equal(original.Columns);
        _ = read.Rows.Should().HaveCount(1);
        _ = read.Rows[0]["company_name"].Should().Be(Instrument.CompanyName);
        _ = read.Rows[0][Snapshot.StatusColumn].Should().Be(SnapshotBuilder.StatusNoProcessedReport);
    }

    [Fact]
    public void Diff_IdenticalSnapshots_HasNoChanges() {
        Snapshot a = MakeSnapshot(("1", "AAA", 13), ("2", "BBB", 10));

        SnapshotDiffResult diff = SnapshotDiff.Compute(a, a);

        _ = diff.HasNoChanges.Should().BeTrue();
        _ = SnapshotDiff.RenderMarkdown(diff, "a", "b", 20).Should().Contain("No differences");
    }

    [Fact]
    public void Diff_ReportsGroupEntryExitFlipsAndMembershipChanges() {
        Snapshot a = MakeSnapshot(("1", "AAA", 14), ("2", "BBB", 13), ("3", "CCC", 16), ("4", "DDD", 10));
        Snapshot b = MakeSnapshot(("1", "AAA", 13), ("2", "BBB", 15), ("3", "CCC", 16), ("5", "EEE", 14));

        SnapshotDiffResult diff = SnapshotDiff.Compute(a, b);

        _ = diff.CommonCount.Should().Be(3);
        _ = diff.OnlyInA.Should().Equal("DDD");
        _ = diff.OnlyInB.Should().Equal("EEE");
        _ = diff.ScoreChanges.Select(r => (r.Symbol, r.Delta)).Should().Equal(("BBB", 2), ("AAA", -1));
        _ = diff.DeltaHistogram.Should().Equal(new Dictionary<int, int> { [-1] = 1, [2] = 1 });

        // Groups since C16: 14+ (the cutoff), 15+ and 16/16.
        _ = diff.Thresholds.Select(t => t.Threshold).Should().Equal(14, 15, 16);
        ThresholdChange fourteen = diff.Thresholds.Single(t => t.Threshold == 14);
        Assert.Equal(2, fourteen.Before); // of the instruments in both: AAA and CCC, then BBB and CCC
        Assert.Equal(2, fourteen.After);
        Assert.Equal(1, diff.Thresholds.Single(t => t.Threshold == 15).Before); // CCC, then BBB and CCC
        Assert.Equal(2, diff.Thresholds.Single(t => t.Threshold == 15).After);
        _ = fourteen.Entered.Select(r => r.Symbol).Should().Equal("BBB");
        _ = fourteen.Left.Select(r => r.Symbol).Should().Equal("AAA");
        ThresholdChange fifteen = diff.Thresholds.Single(t => t.Threshold == 15);
        _ = fifteen.Entered.Select(r => r.Symbol).Should().Equal("BBB");
        _ = fifteen.Left.Should().BeEmpty();

        // MakeSnapshot passes the first <score> checks, so AAA flips c14 P→F and BBB flips c14, c15 F→P.
        _ = diff.CheckFlips["c14"].Should().Equal(new Dictionary<string, int> { ["F→P"] = 1, ["P→F"] = 1 });
        _ = diff.CheckFlips["c15"].Should().Equal(new Dictionary<string, int> { ["F→P"] = 1 });
        _ = diff.ColumnChanges[Snapshot.ScoreColumn].Should().Be(2);
    }

    [Fact]
    public void Diff_RowWithoutScore_IsOutsideEveryGroup() {
        Snapshot a = MakeSnapshot(("1", "AAA", 14));
        Snapshot b = MakeSnapshot(("1", "AAA", null));

        SnapshotDiffResult diff = SnapshotDiff.Compute(a, b);

        _ = diff.Thresholds.Single(t => t.Threshold == 14).Left.Select(r => r.Symbol).Should().Equal("AAA");
        _ = diff.StatusChanges.Should().ContainSingle().Which.Should().Be(("AAA", "ok", "error:OverflowException"));
        _ = diff.CheckFlips["c01"].Should().Equal(new Dictionary<string, int> { ["P→-"] = 1 });
    }

    [Fact]
    public void ParsedArgs_ParsesOptionsFlagsAndPositionals() {
        ParsedArgs parsed = ParsedArgs.Parse(["a.csv", "--top", "5", "--execute", "b.csv"], ["--top"], ["--execute"]);

        _ = parsed.Positionals.Should().Equal("a.csv", "b.csv");
        _ = parsed.GetInt("--top", 20).Should().Be(5);
        _ = parsed.Has("--execute").Should().BeTrue();
    }

    [Theory]
    [InlineData("--unknown")]
    [InlineData("--top")]
    public void ParsedArgs_BadOption_ThrowsUsageException(string arg) {
        Action act = () => ParsedArgs.Parse([arg], ["--top"], []);

        _ = act.Should().Throw<UsageException>();
    }

    /// <summary>Rows whose first <c>score</c> checks pass; a null score means an unreadable report.</summary>
    private static Snapshot MakeSnapshot(params (string Id, string Symbol, int? Score)[] rows) {
        var built = new List<IReadOnlyDictionary<string, string>>();
        foreach ((string id, string symbol, int? score) in rows) {
            var row = SnapshotRowBuilder.Columns.ToDictionary(c => c, _ => "0", StringComparer.Ordinal);
            row[Snapshot.InstrumentIdColumn] = id;
            row[Snapshot.SymbolColumn] = symbol;
            row["company_name"] = symbol;
            row[Snapshot.StatusColumn] = score is null ? "error:OverflowException" : SnapshotRowBuilder.StatusOk;
            row[Snapshot.ScoreColumn] = score?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
            for (int i = 0; i < SnapshotRowBuilder.NumChecks; i++)
                row[SnapshotRowBuilder.CheckColumns[i]] = score is null ? string.Empty : i < score ? "P" : "F";
            built.Add(row);
        }

        return new Snapshot(SnapshotRowBuilder.Columns, built);
    }


    // T9: the diff by scorecard, in the form of LLD 11.4's expected footprint (each group's 14+, 15+ and 16/16 before and after)

    /// <summary>Rows with a scorecard (or, with <paramref name="withScorecardColumn"/> false, an older snapshot's fin_group).</summary>
    private static Snapshot MakeGroupedSnapshot(bool withScorecardColumn, params (string Id, string Symbol, int? Score, string Group)[] rows) {
        List<string> columns = [.. SnapshotRowBuilder.Columns];
        if (!withScorecardColumn)
            _ = columns.Remove("scorecard");
        var built = new List<IReadOnlyDictionary<string, string>>();
        foreach ((string id, string symbol, int? score, string group) in rows) {
            var row = columns.ToDictionary(c => c, _ => string.Empty, StringComparer.Ordinal);
            row[Snapshot.InstrumentIdColumn] = id;
            row[Snapshot.SymbolColumn] = symbol;
            row[Snapshot.StatusColumn] = score is null ? SnapshotRowBuilder.StatusRebuilding : SnapshotRowBuilder.StatusOk;
            row[Snapshot.ScoreColumn] = score?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
            if (score is not null) {
                if (withScorecardColumn)
                    row["scorecard"] = group;
                row["fin_group"] = group == "Ordinary" ? string.Empty : group;
            }
            built.Add(row);
        }
        return new Snapshot(columns, built);
    }

    [Fact]
    public void Compute_WhenCompaniesAreOnDifferentScorecards_CountsEachScorecardsGroupsBeforeAndAfter() {
        Snapshot a = MakeGroupedSnapshot(true, ("1", "AAA", 14, "Ordinary"), ("2", "BBB", 13, "Ordinary"), ("3", "CCC", 16, "Bank"), ("4", "DDD", 15, "Insurer"));
        Snapshot b = MakeGroupedSnapshot(true, ("1", "AAA", 13, "Ordinary"), ("2", "BBB", 15, "Ordinary"), ("3", "CCC", 16, "Bank"), ("4", "DDD", 14, "Insurer"));

        SnapshotDiffResult diff = SnapshotDiff.Compute(a, b);

        Assert.Equal(["Ordinary", "Bank", "Insurer"], diff.ByScorecard.Select(s => s.Scorecard));
        ScorecardDiff ordinary = diff.ByScorecard[0];
        Assert.Equal(2, ordinary.Instruments);
        Assert.Equal(2, ordinary.ScoreChanges);
        Assert.Equal([new GroupCount(14, 1, 1), new GroupCount(15, 0, 1), new GroupCount(16, 0, 0)], ordinary.Groups);
        Assert.Equal([new GroupCount(14, 1, 1), new GroupCount(15, 1, 1), new GroupCount(16, 1, 1)], diff.ByScorecard[1].Groups);
        Assert.Equal(0, diff.ByScorecard[1].ScoreChanges);
        Assert.Equal([new GroupCount(14, 1, 1), new GroupCount(15, 1, 0), new GroupCount(16, 0, 0)], diff.ByScorecard[2].Groups);

        string markdown = SnapshotDiff.RenderMarkdown(diff, "a", "b", 20);
        Assert.Contains("## By Scorecard", markdown);
        Assert.Contains("| Scorecard | Instruments | Score changes | 14+ | 15+ | 16/16 |", markdown);
        Assert.Contains("| Ordinary | 2 | 2 | 1 → 1 | 0 → 1 | 0 → 0 |", markdown);
        Assert.Contains("| Insurer | 1 | 1 | 1 → 1 | 1 → 0 | 0 → 0 |", markdown);
        Assert.Contains("- **14+**: 3 → 3 (1 entered, 1 left)", markdown);
    }

    [Fact]
    public void Compute_WhenTheOlderSnapshotHasNoScorecardColumn_TakesTheGroupFromFinGroup() {
        // Snapshots before T9 have fin_group (V5) but no scorecard column
        Snapshot a = MakeGroupedSnapshot(false, ("1", "AAA", 14, "Ordinary"), ("3", "CCC", 16, "Bank"));
        Snapshot b = MakeGroupedSnapshot(false, ("1", "AAA", 13, "Ordinary"), ("3", "CCC", 15, "Bank"));

        SnapshotDiffResult diff = SnapshotDiff.Compute(a, b);

        Assert.Equal(["Ordinary", "Bank"], diff.ByScorecard.Select(s => s.Scorecard));
        Assert.Equal(new GroupCount(16, 1, 0), diff.ByScorecard[1].Groups[2]);
    }

    [Fact]
    public void Compute_WhenACompanyIsScoredOnlyInOneSnapshot_TakesItsGroupFromThatOne() {
        // DDD moved from the lender to the bank group (a sector change): counted under B's group
        Snapshot a = MakeGroupedSnapshot(true, ("1", "AAA", null, ""), ("2", "BBB", 15, "Lender"), ("3", "CCC", null, ""), ("4", "DDD", 12, "Lender"));
        Snapshot b = MakeGroupedSnapshot(true, ("1", "AAA", 14, "Bank"), ("2", "BBB", null, ""), ("3", "CCC", null, ""), ("4", "DDD", 12, "Bank"));

        SnapshotDiffResult diff = SnapshotDiff.Compute(a, b);

        Assert.Equal(["Bank", "Lender", "(not scored)"], diff.ByScorecard.Select(s => s.Scorecard));
        Assert.Equal(2, diff.ByScorecard[0].Instruments);
        Assert.Equal(1, diff.ByScorecard[1].Instruments);
        Assert.Equal(new GroupCount(14, 0, 1), diff.ByScorecard[0].Groups[0]);
        Assert.Equal(new GroupCount(14, 1, 0), diff.ByScorecard[1].Groups[0]);
        Assert.Equal(1, diff.ByScorecard[2].Instruments);
    }
}
