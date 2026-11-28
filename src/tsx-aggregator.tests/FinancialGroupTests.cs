using FluentAssertions;
using tsx_aggregator.models;

namespace tsx_aggregator.tests;

/// <summary>V5: the group of a financial company from TMX's sector and industry, with the agreed exceptions.</summary>
public class FinancialGroupTests {
    [Theory]
    [InlineData("RY", "Finance", "Banking", FinancialGroup.Bank)]
    [InlineData("EQB", "Finance", "Banking", FinancialGroup.Bank)]
    [InlineData("GSY", "Finance", "Credit Finance", FinancialGroup.Lender)]
    [InlineData("MFC", "Finance", "Insurance", FinancialGroup.Insurer)]
    [InlineData("ELF", "Finance", "Insurance", FinancialGroup.Insurer)]
    [InlineData("FFH.U", "Finance", "Insurance", FinancialGroup.Insurer)]
    [InlineData("SEC", "Finance", "Asset Management Services", FinancialGroup.Investment)]
    [InlineData("PHYS", "Finance", "Asset Management Services", FinancialGroup.Investment)]
    public void ByIndustry(string symbol, string sector, string industry, FinancialGroup expected) =>
        _ = FinancialGroups.Of(symbol, sector, industry).Should().Be(expected);

    [Theory]
    [InlineData("X", "Finance", "Capital Markets")]                 // an exchange: ordinary cash flow
    [InlineData("CXI", "Finance", "Capital Markets")]
    [InlineData("SLT", "Finance", "Diversified Financial Services")]
    [InlineData("TBL", "Industrials", "Industrial Equipment Distributors")]
    [InlineData("RY", "Industrials", "Banking")]                    // the industry counts only in the Finance sector
    [InlineData("ABC", null, null)]
    [InlineData("ABC", "Finance", null)]
    public void Ordinary(string symbol, string? sector, string? industry) =>
        _ = FinancialGroups.Of(symbol, sector, industry).Should().BeNull();

    [Theory]
    [InlineData("AI", "Finance", "Banking", FinancialGroup.Lender)]
    [InlineData("FC", "Finance", "Banking", FinancialGroup.Lender)]
    [InlineData("MKP", "Finance", "Banking", FinancialGroup.Lender)]
    [InlineData("TF", "Finance", "Banking", FinancialGroup.Lender)]
    [InlineData("PNP", "Finance", "Capital Markets", FinancialGroup.Investment)]
    [InlineData("EFN", "Industrials", "Corporate Services", FinancialGroup.Lender)]
    [InlineData("DC.A", "Materials", "Mining", FinancialGroup.Investment)]
    [InlineData("CKI", "Consumer Discretionary", "Hotels, Lodging & Leisure", FinancialGroup.Investment)]
    [InlineData("MMP.UN", null, null, FinancialGroup.Investment)]
    public void Exceptions_ToAGroup(string symbol, string? sector, string? industry, FinancialGroup expected) =>
        _ = FinancialGroups.Of(symbol, sector, industry).Should().Be(expected);

    [Theory]
    [InlineData("DLCG", "Banking")]
    [InlineData("AGF.B", "Asset Management Services")]
    [InlineData("FSZ", "Asset Management Services")]
    [InlineData("IGM", "Asset Management Services")]
    [InlineData("SII", "Asset Management Services")]
    [InlineData("OLY", "Asset Management Services")]
    [InlineData("CF", "Asset Management Services")]
    [InlineData("BAM", "Asset Management Services")]
    [InlineData("BBUC", "Asset Management Services")]
    [InlineData("BN", "Asset Management Services")]
    public void Exceptions_ToTheOrdinaryScorecard(string symbol, string industry) =>
        _ = FinancialGroups.Of(symbol, "Finance", industry).Should().BeNull();
}
