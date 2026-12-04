using System.Globalization;
using GaWeCodes.Thessera.Analyzers;

namespace GaWeCodes.Thessera.Tests;

public sealed class CommandHandlerDispatchAnalyzerTests
{
    private const string Prelude = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using GaWeCodes.Thessera.Application.Cqrs;
        using GaWeCodes.Thessera.Application.Results;
        using Microsoft.Extensions.DependencyInjection;

        namespace Snippet;

        public sealed record SampleCommand : ICommand;

        public sealed record SampleCommandWithResult : ICommand<int>;

        public sealed record SampleQuery : IQuery<int>;
        """;

    [Theory]
    [InlineData("ISender")]
    [InlineData("IServiceProvider")]
    [InlineData("IServiceScopeFactory")]
    public async Task ACommandHandlerInjectingAWayToDispatch_IsFlagged(string dependency)
    {
        var source = Prelude + $$"""

            public sealed class SampleCommandHandler : ICommandHandler<SampleCommand>
            {
                public SampleCommandHandler({{dependency}} dependency) { }

                public Task<Result> HandleAsync(SampleCommand command, CancellationToken cancellationToken) =>
                    Task.FromResult(Result.Success());
            }
            """;

        var diagnostics = await AnalyzerTestHarness.GetDiagnosticsAsync(
            new CommandHandlerDispatchAnalyzer(),
            source,
            referenceStores: true);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(CommandHandlerDispatchAnalyzer.DiagnosticId, diagnostic.Id);
        Assert.Contains("SampleCommandHandler", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains($"'{dependency}'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACommandHandlerWithAResultInjectingISender_IsFlagged()
    {
        var source = Prelude + """

            public sealed class SampleCommandHandler : ICommandHandler<SampleCommandWithResult, int>
            {
                public SampleCommandHandler(ISender sender) { }

                public Task<Result<int>> HandleAsync(SampleCommandWithResult command, CancellationToken cancellationToken) =>
                    Task.FromResult(Result.Success<int>(0));
            }
            """;

        var diagnostics = await AnalyzerTestHarness.GetDiagnosticsAsync(
            new CommandHandlerDispatchAnalyzer(),
            source,
            referenceStores: true);

        Assert.Equal(CommandHandlerDispatchAnalyzer.DiagnosticId, Assert.Single(diagnostics).Id);
    }

    [Fact]
    public async Task ACommandHandlerInjectingAnInterfaceThatExtendsISender_IsFlagged()
    {
        var source = Prelude + """

            public interface ITracingSender : ISender;

            public sealed class SampleCommandHandler : ICommandHandler<SampleCommand>
            {
                public SampleCommandHandler(ITracingSender sender) { }

                public Task<Result> HandleAsync(SampleCommand command, CancellationToken cancellationToken) =>
                    Task.FromResult(Result.Success());
            }
            """;

        var diagnostics = await AnalyzerTestHarness.GetDiagnosticsAsync(
            new CommandHandlerDispatchAnalyzer(),
            source,
            referenceStores: true);

        Assert.Equal(CommandHandlerDispatchAnalyzer.DiagnosticId, Assert.Single(diagnostics).Id);
    }

    [Fact]
    public async Task AQueryHandlerInjectingISender_IsNotFlagged()
    {
        var source = Prelude + """

            public sealed class SampleQueryHandler : IQueryHandler<SampleQuery, int>
            {
                public SampleQueryHandler(ISender sender) { }

                public Task<Result<int>> HandleAsync(SampleQuery query, CancellationToken cancellationToken) =>
                    Task.FromResult(Result.Success<int>(0));
            }
            """;

        var diagnostics = await AnalyzerTestHarness.GetDiagnosticsAsync(
            new CommandHandlerDispatchAnalyzer(),
            source,
            referenceStores: true);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task ATypeThatIsNotAHandlerInjectingISender_IsNotFlagged()
    {
        var source = Prelude + """

            public sealed class Endpoint
            {
                public Endpoint(ISender sender) { }
            }
            """;

        var diagnostics = await AnalyzerTestHarness.GetDiagnosticsAsync(
            new CommandHandlerDispatchAnalyzer(),
            source,
            referenceStores: true);

        Assert.Empty(diagnostics);
    }
}
