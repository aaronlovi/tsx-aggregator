using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace tsx_aggregator.models;

/// <summary>
/// V5: the financial companies scored on the financial scorecard instead of the ordinary one, because their operating
/// cash flow is mostly deposits, premiums or investments moving through.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<FinancialGroup>))]
public enum FinancialGroup {
    Bank,
    Lender,
    Insurer,
    /// <summary>Investment companies, closed-end funds, split shares and holding companies.</summary>
    Investment,
}

/// <summary>
/// The group of a company from TMX's sector and industry (instruments.sector / industry), with the exceptions the owner
/// agreed on 2026-11-28 ("TSX Scoring Model Improvements" 2.5): TMX's industries are too coarse for asset management,
/// and a few financials are filed under other sectors. Null: the ordinary scorecard.
/// </summary>
public static class FinancialGroups {
    private const string Finance = "Finance";

    /// <summary>The group by TMX industry, within the Finance sector.</summary>
    private static readonly Dictionary<string, FinancialGroup> ByIndustry = new(StringComparer.Ordinal) {
        ["Banking"] = FinancialGroup.Bank,
        ["Credit Finance"] = FinancialGroup.Lender,
        ["Insurance"] = FinancialGroup.Insurer,
        // Investment companies, funds and trusts; the asset managers among them are exceptions below
        ["Asset Management Services"] = FinancialGroup.Investment,
    };

    /// <summary>Instruments whose group is not their industry's; null: the ordinary scorecard.</summary>
    private static readonly Dictionary<string, FinancialGroup?> Exceptions = new(StringComparer.Ordinal) {
        // Mortgage investment corporations and a loan company, filed under Banking
        ["AI"] = FinancialGroup.Lender,
        ["FC"] = FinancialGroup.Lender,
        ["MKP"] = FinancialGroup.Lender,
        ["TF"] = FinancialGroup.Lender,
        // A mortgage broker franchisor, filed under Banking: ordinary cash flow
        ["DLCG"] = null,
        // Asset managers and a broker, filed under Asset Management Services: ordinary cash flow (2.5)
        ["AGF.B"] = null,
        ["FSZ"] = null,
        ["IGM"] = null,
        ["SII"] = null,
        ["OLY"] = null,
        ["CF"] = null,
        ["BAM"] = null,
        ["BBUC"] = null,
        ["BN"] = null,
        // An investment company filed under Capital Markets
        ["PNP"] = FinancialGroup.Investment,
        // Financials filed under other sectors, or none
        ["EFN"] = FinancialGroup.Lender,       // Industrials / Corporate Services: fleet leasing
        ["DC.A"] = FinancialGroup.Investment,  // Materials / Mining
        ["CKI"] = FinancialGroup.Investment,   // Consumer Discretionary / Hotels
        ["MMP.UN"] = FinancialGroup.Investment, // no sector: a closed-end fund
    };

    public static FinancialGroup? Of(string instrumentSymbol, string? sector, string? industry) {
        if (Exceptions.TryGetValue(instrumentSymbol, out FinancialGroup? exception))
            return exception;
        return sector == Finance && industry is not null && ByIndustry.TryGetValue(industry, out FinancialGroup group) ? group : null;
    }
}
