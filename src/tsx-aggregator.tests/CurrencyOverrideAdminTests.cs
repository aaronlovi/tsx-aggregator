using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using dbm_persistence;
using FluentAssertions;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using tsx_aggregator.models;
using tsx_aggregator.Services;
using tsx_aggregator.shared;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>AdminService's reporting-currency overrides (X1): validation, dry run, set and clear.</summary>
public class CurrencyOverrideAdminTests {
    private sealed class TestServerCallContext : ServerCallContext {
        protected override string MethodCore => "test";
        protected override string HostCore => "localhost";
        protected override string PeerCore => "test";
        protected override DateTime DeadlineCore => DateTime.MaxValue;
        protected override Metadata RequestHeadersCore => [];
        protected override CancellationToken CancellationTokenCore => CancellationToken.None;
        protected override Metadata ResponseTrailersCore => [];
        protected override Status StatusCore { get; set; }
        protected override WriteOptions? WriteOptionsCore { get; set; }
        protected override AuthContext AuthContextCore => new(null, []);
        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options) => throw new NotSupportedException();
        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;
    }

    private static readonly DateTimeOffset Created = new(2026, 11, 28, 17, 0, 0, TimeSpan.Zero);
    private readonly Mock<IDbmService> _dbm = new(MockBehavior.Strict);
    private readonly List<ReportingCurrencyOverrideDto> _overrides = [];
    private readonly List<(long Id, string? Currency, string Reason)> _writes = [];

    public CurrencyOverrideAdminTests() {
        _ = _dbm.Setup(d => d.GetRequeueCandidates(It.IsAny<CancellationToken>()))
            .ReturnsAsync((Result.SUCCESS, (IReadOnlyList<RequeueCandidateDto>)[new(7, "HMMC", true, false), new(8, "RY", true, false)]));
        _ = _dbm.Setup(d => d.GetReportingCurrencyOverrides(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => (Result.SUCCESS, (IReadOnlyList<ReportingCurrencyOverrideDto>)_overrides.ToList()));
        _ = _dbm.Setup(d => d.SetReportingCurrencyOverride(It.IsAny<long>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((long id, string? currency, string reason, DateTimeOffset _, CancellationToken _) => {
                _writes.Add((id, currency, reason));
                return Result.SUCCESS;
            });
    }

    private AdminSvc Service() =>
        new([], Options.Create(new HostedServicesOptions()), _dbm.Object, NullLogger<AdminSvc>.Instance);

    private Task<SetCurrencyOverrideReply> Set(string symbol, string currency, string reason = "USD since 2025-12-31", bool execute = true) =>
        Service().SetCurrencyOverride(new() { InstrumentSymbol = symbol, Currency = currency, Reason = reason, Execute = execute }, new TestServerCallContext());

    [Fact]
    public async Task Get_ListsTheOverrides() {
        _overrides.Add(new(7, "HMMC", "USD", "USD since 2025-12-31", Created));

        GetCurrencyOverridesReply reply = await Service().GetCurrencyOverrides(new(), new TestServerCallContext());

        _ = reply.Success.Should().BeTrue();
        _ = reply.Overrides.Should().ContainSingle();
        _ = reply.Overrides[0].InstrumentSymbol.Should().Be("HMMC");
        _ = reply.Overrides[0].Currency.Should().Be("USD");
        _ = reply.Overrides[0].Reason.Should().Be("USD since 2025-12-31");
        _ = reply.Overrides[0].CreatedDate.ToDateTimeOffset().Should().Be(Created);
    }

    [Fact]
    public async Task Set_Execute_WritesIt_UpperCased() {
        SetCurrencyOverrideReply reply = await Set("hmmc", "usd");

        _ = reply.Success.Should().BeTrue(reply.ErrorMessage);
        _ = reply.Executed.Should().BeTrue();
        _ = reply.PreviousCurrency.Should().BeEmpty();
        _ = _writes.Should().Equal((7L, "USD", "USD since 2025-12-31"));
    }

    [Fact]
    public async Task Set_DryRun_WritesNothing_AndSaysWhatItReplaces() {
        _overrides.Add(new(7, "HMMC", "AUD", "old", Created));

        SetCurrencyOverrideReply reply = await Set("HMMC", "USD", execute: false);

        _ = reply.Success.Should().BeTrue();
        _ = reply.Executed.Should().BeFalse();
        _ = reply.PreviousCurrency.Should().Be("AUD");
        _ = _writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Clear_Execute_WritesANullCurrency() {
        _overrides.Add(new(7, "HMMC", "USD", "old", Created));

        SetCurrencyOverrideReply reply = await Set("HMMC", "", reason: "");

        _ = reply.Success.Should().BeTrue(reply.ErrorMessage);
        _ = reply.Executed.Should().BeTrue();
        _ = reply.PreviousCurrency.Should().Be("USD");
        _ = _writes.Should().Equal((7L, (string?)null, ""));
    }

    [Fact]
    public async Task Clear_WithoutAnOverride_DoesNothing() {
        SetCurrencyOverrideReply reply = await Set("HMMC", "", reason: "");

        _ = reply.Success.Should().BeTrue();
        _ = reply.Executed.Should().BeFalse();
        _ = _writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("GBP")]
    [InlineData("HKD")]
    [InlineData("CAD")]
    public async Task SetCurrencyOverride_WhenTheCoreFetchesRatesForTheCurrency_AcceptsIt(string currency) {
        // T8b: the currencies with rates are CAD and the core's fx_rates series, no longer X1's four
        SetCurrencyOverrideReply reply = await Set("HMMC", currency);

        Assert.True(reply.Success, reply.ErrorMessage);
        Assert.Equal([(7L, (string?)currency, "USD since 2025-12-31")], _writes);
    }

    [Theory]
    [InlineData("XYZ", "USD", "reason", "not a listed instrument")]
    [InlineData("HMMC", "JPY", "reason", "no rate")]
    [InlineData("HMMC", "US", "reason", "no rate")]
    [InlineData("HMMC", "USD", " ", "reason")]
    public async Task Set_Rejects(string symbol, string currency, string reason, string message) {
        SetCurrencyOverrideReply reply = await Set(symbol, currency, reason);

        _ = reply.Success.Should().BeFalse();
        _ = reply.ErrorMessage.Should().Contain(message);
        _ = _writes.Should().BeEmpty();
    }
}
