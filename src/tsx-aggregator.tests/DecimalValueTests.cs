using tsx_aggregator.shared;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>Optional gRPC figures: a null decimal is an unset <see cref="DecimalValue"/> field, and back.</summary>
public class DecimalValueTests {
    [Fact]
    public void FromNullable_WhenNull_GivesNull() => Assert.Null(DecimalValue.FromNullable(null));

    [Fact]
    public void FromNullable_WhenGivenAValue_KeepsIt() => Assert.Equal(-12.5m, (decimal)DecimalValue.FromNullable(-12.5m)!);

    [Fact]
    public void ToNullable_WhenNull_GivesNull() => Assert.Null(DecimalValue.ToNullable(null));

    [Fact]
    public void ToNullable_WhenGivenAValue_KeepsIt() => Assert.Equal(3.25m, DecimalValue.ToNullable(new DecimalValue(3, 250_000_000)));
}
