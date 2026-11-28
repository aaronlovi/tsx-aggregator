using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.Extensions.Configuration;
using Moq;
using tsx_aggregator.Services;
using tsx_ops;
using tsx_ops.Commands;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>tsx-ops currency-override: show, set and clear a company's reporting currency through AdminService (X1).</summary>
public class TsxOpsCurrencyOverrideCommandTests {
    private readonly Mock<AdminService.AdminServiceClient> _client = new();
    private readonly StringWriter _output = new();
    private readonly List<SetCurrencyOverrideRequest> _requests = [];
    private SetCurrencyOverrideReply _setReply = new() { Success = true };

    public TsxOpsCurrencyOverrideCommandTests() {
        _ = _client.Setup(c => c.GetCurrencyOverridesAsync(It.IsAny<GetCurrencyOverridesRequest>(), null, null, It.IsAny<CancellationToken>()))
            .Returns(() => {
                var reply = new GetCurrencyOverridesReply { Success = true };
                reply.Overrides.Add(new CurrencyOverride {
                    InstrumentSymbol = "HMMC", Currency = "USD", Reason = "USD since 2025-12-31",
                    CreatedDate = Timestamp.FromDateTimeOffset(new DateTimeOffset(2026, 11, 28, 17, 0, 0, TimeSpan.Zero)),
                });
                return Call(reply);
            });
        _ = _client.Setup(c => c.SetCurrencyOverrideAsync(It.IsAny<SetCurrencyOverrideRequest>(), null, null, It.IsAny<CancellationToken>()))
            .Returns((SetCurrencyOverrideRequest r, Metadata _, DateTime? _, CancellationToken _) => {
                _requests.Add(r);
                return Call(_setReply.Clone());
            });
    }

    private static AsyncUnaryCall<T> Call<T>(T reply) =>
        new(Task.FromResult(reply), Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => [], () => { });

    private async Task<int> Run(params string[] args) {
        IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        using OpsContext context = OpsContext.CreateForTests(config, _output);
        return await new CurrencyOverrideCommand(_ => _client.Object).RunAsync(args, context, CancellationToken.None);
    }

    [Fact]
    public async Task Show_ListsThem() {
        (await Run("show")).Should().Be(ExitCodes.Ok);
        _output.ToString().Should().Contain("HMMC USD").And.Contain("2026-11-28").And.Contain("USD since 2025-12-31");
    }

    [Fact]
    public async Task Set_WithoutExecute_IsADryRun() {
        (await Run("set", "HMMC", "USD", "--reason", "USD since 2025-12-31")).Should().Be(ExitCodes.Ok);

        _requests.Should().ContainSingle();
        _requests[0].Execute.Should().BeFalse();
        _requests[0].InstrumentSymbol.Should().Be("HMMC");
        _requests[0].Currency.Should().Be("USD");
        _requests[0].Reason.Should().Be("USD since 2025-12-31");
        _output.ToString().Should().Contain("Dry run").And.Contain("--execute");
    }

    [Fact]
    public async Task Set_Execute_SaysItIsDone() {
        _setReply = new() { Success = true, Executed = true };

        (await Run("set", "HMMC", "USD", "--reason", "USD since 2025-12-31", "--execute")).Should().Be(ExitCodes.Ok);

        _requests[0].Execute.Should().BeTrue();
        _output.ToString().Should().Contain("HMMC").And.Contain("USD").And.Contain("next read");
    }

    [Fact]
    public async Task Clear_SendsAnEmptyCurrency() {
        _setReply = new() { Success = true, Executed = true, PreviousCurrency = "USD" };

        (await Run("clear", "HMMC", "--execute")).Should().Be(ExitCodes.Ok);

        _requests[0].Currency.Should().BeEmpty();
        _requests[0].Execute.Should().BeTrue();
        _output.ToString().Should().Contain("HMMC").And.Contain("cleared");
    }

    [Fact]
    public async Task AnError_FromTheService_IsAnError() {
        _setReply = new() { Success = false, ErrorMessage = "GBP has no rate" };

        (await Run("set", "HMMC", "GBP", "--reason", "x", "--execute")).Should().Be(ExitCodes.Error);
        _output.ToString().Should().Contain("GBP has no rate");
    }

    [Theory]
    [InlineData("set", "HMMC", "USD")]          // no reason
    [InlineData("set", "HMMC")]                 // no currency
    [InlineData("clear")]                       // no symbol
    [InlineData("rename", "HMMC")]
    public async Task BadArguments_AreAUsageError(params string[] args) {
        Func<Task> run = () => Run(args);
        await run.Should().ThrowAsync<UsageException>();
        _requests.Should().BeEmpty();
    }
}
