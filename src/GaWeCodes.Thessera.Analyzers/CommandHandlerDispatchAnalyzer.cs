using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace GaWeCodes.Thessera.Analyzers;

/// <summary>
/// Flags a command handler whose constructor injects <c>ISender</c>, <c>IServiceProvider</c> or
/// <c>IServiceScopeFactory</c> - a way to dispatch another command or query from inside the command.
/// </summary>
/// <remarks>
/// <c>ISender</c> resolves from the command's own scope, so a command sent from a handler runs its
/// own unit-of-work behaviour on the same <c>DbContext</c> or <c>IDocumentSession</c>, and its commit
/// writes the outer command's changes early, outside the transaction the outer command controls. A
/// service provider or scope factory reaches the same sender, or a fresh scope whose commit is a
/// second transaction inside one command. A value another aggregate owns is read through a narrow
/// read-only interface instead, and a change to another aggregate follows through a domain-event
/// policy.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CommandHandlerDispatchAnalyzer : DiagnosticAnalyzer
{
    /// <summary>The diagnostic id this analyzer reports.</summary>
    public const string DiagnosticId = "THSS0010";

    private const string SenderMetadataName = "GaWeCodes.Thessera.Application.Cqrs.ISender";
    private const string ServiceScopeFactoryMetadataName = "Microsoft.Extensions.DependencyInjection.IServiceScopeFactory";
    private const string ServiceProviderMetadataName = "System.IServiceProvider";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Command handler injects a way to dispatch from inside the command",
        messageFormat: "Command handler '{0}' injects '{1}', which can dispatch another command or query " +
            "from inside this one; read another aggregate's value through a narrow read-only interface, " +
            "and change another aggregate through a domain-event policy",
        category: "Thessera.Design",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A command sent from inside a command handler runs in the same scope, and its unit " +
            "of work commits the outer command's changes early, outside the transaction the outer command " +
            "controls. IServiceProvider and IServiceScopeFactory reach the same sender, or a second " +
            "transaction inside one command.");

    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(Rule);

    /// <inheritdoc/>
    public override void Initialize(AnalysisContext context)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static compilationContext =>
        {
            var commandHandler = compilationContext.Compilation.ResolveType(ThesseraSymbols.CommandHandlerMetadataName, ThesseraSymbols.ApplicationAssemblyName);
            var commandHandlerWithResult = compilationContext.Compilation.ResolveType(ThesseraSymbols.CommandHandlerWithResultMetadataName, ThesseraSymbols.ApplicationAssemblyName);

            if (commandHandler is null && commandHandlerWithResult is null)
            {
                return;
            }

            compilationContext.RegisterSymbolAction(
                symbolContext => Analyze(symbolContext, commandHandler, commandHandlerWithResult),
                SymbolKind.NamedType);
        });
    }

    private static void Analyze(
        SymbolAnalysisContext context,
        INamedTypeSymbol? commandHandler,
        INamedTypeSymbol? commandHandlerWithResult)
    {
        var type = (INamedTypeSymbol)context.Symbol;

        if (type is not { TypeKind: TypeKind.Class, IsAbstract: false })
        {
            return;
        }

        var isCommandHandler =
            (commandHandler is not null && type.ImplementsOpenGeneric(commandHandler)) ||
            (commandHandlerWithResult is not null && type.ImplementsOpenGeneric(commandHandlerWithResult));

        if (!isCommandHandler)
        {
            return;
        }

        foreach (var constructor in type.InstanceConstructors)
        {
            foreach (var parameter in constructor.Parameters)
            {
                if (!CanDispatch(parameter.Type))
                {
                    continue;
                }

                context.ReportDiagnostic(Diagnostic.Create(
                    Rule,
                    parameter.Locations.IsEmpty ? type.Locations.FirstOrDefault() ?? Location.None : parameter.Locations[0],
                    type.Name,
                    parameter.Type.Name));
            }
        }
    }

    private static bool CanDispatch(ITypeSymbol parameterType) =>
        IsOrImplements(parameterType, SenderMetadataName) ||
        IsOrImplements(parameterType, ServiceProviderMetadataName) ||
        IsOrImplements(parameterType, ServiceScopeFactoryMetadataName);

    private static bool IsOrImplements(ITypeSymbol type, string metadataName) =>
        HasMetadataName(type, metadataName) || type.AllInterfaces.Any(candidate => HasMetadataName(candidate, metadataName));

    private static bool HasMetadataName(ITypeSymbol type, string metadataName) =>
        type.ContainingNamespace is { } containingNamespace &&
        string.Equals(containingNamespace.ToDisplayString() + "." + type.MetadataName, metadataName, StringComparison.Ordinal);
}
