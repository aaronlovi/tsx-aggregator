namespace tsx_aggregator.shared;

public partial class DecimalValue {
    private const decimal NanoFactor = 1_000_000_000;

    public DecimalValue(long units, int nanos) {
        Units = units;
        Nanos = nanos;
    }

    public static implicit operator decimal(DecimalValue grpcDecimal) {
        return grpcDecimal.Units + grpcDecimal.Nanos / NanoFactor;
    }

    /// <summary>A nullable figure for an optional field: null leaves the field unset.</summary>
    public static DecimalValue? FromNullable(decimal? value) => value is decimal v ? v : null;

    /// <summary>An optional field's figure: null when the field is unset.</summary>
    public static decimal? ToNullable(DecimalValue? value) => value is null ? null : (decimal)value;

    public static implicit operator DecimalValue(decimal value) {
        var units = decimal.ToInt64(value);
        var nanos = decimal.ToInt32((value - units) * NanoFactor);
        return new DecimalValue(units, nanos);
    }
}
