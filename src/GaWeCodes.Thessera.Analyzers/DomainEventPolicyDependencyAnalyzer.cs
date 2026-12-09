using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace GaWeCodes.Thessera.Analyzers;

/// <summary>
/// Flags a domain-event policy whose constructor takes a dependency.
/// </summary>
/// <remarks>
/// A retried policy message decides its commands again, and each command's identity is derived from
/// its position among the commands decided, so that the commands that already committed are skipped.
/// That holds only while <c>Decide</c> decides the same commands, in the same order, from the same
/// event. A dependency is the usual way an answer that can change between two attempts gets in. A
/// logger is exempt, since writing to it cannot change what <c>Decide</c> returns. A warning, not an
/// error: a dependency that cannot change, such as configuration, is suppressed on the policy with a
/// justification.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DomainEventPolicyDependencyAnalyzer : DiagnosticAnalyzer
{
    /// <summary>The diagnostic id this analyzer reports.</summary>
    public const string DiagnosticId = "THSS0012";

    private const string LoggerMetadataName = "Microsoft.Extensions.Logging.ILogger";
    private const string LoggingAbstractionsAssemblyName = "Microsoft.Extensions.Logging.Abstractions";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Domain-event policy takes a dependency",
        messageFormat: "Domain-event policy '{0}' injects '{1}'; Decide must decide the same commands from the " +
            "same event on every attempt, so put what it needs into the event, or into the commands' handlers",
        category: "Thessera.Design",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A retried policy skips the commands that already committed by their position among the " +
            "commands Decide returns. A dependency whose answer changes between two attempts shifts those " +
            "positions, and a command that never ran is then skipped as if it had.");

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
            var policy = compilationContext.Compilation.ResolveType(
                ThesseraSymbols.DomainEventPolicyMetadataName,
                ThesseraSymbols.ApplicationAssemblyName);

            if (policy is null)
            {
                return;
            }

            var logger = compilationContext.Compilation.ResolveType(LoggerMetadataName, LoggingAbstractionsAssemblyName);

            compilationContext.RegisterSymbolAction(
                symbolContext => Analyze(symbolContext, policy, logger),
                SymbolKind.NamedType);
        });
    }

    private static bool IsLogger(ITypeSymbol type, INamedTypeSymbol? logger) =>
        logger is not null
        && (SymbolEqualityComparer.Default.Equals(type, logger)
            || type.AllInterfaces.Any(candidate => SymbolEqualityComparer.Default.Equals(candidate, logger)));

    private static void Analyze(SymbolAnalysisContext context, INamedTypeSymbol policy, INamedTypeSymbol? logger)
    {
        var type = (INamedTypeSymbol)context.Symbol;

        if (type is not { TypeKind: TypeKind.Class, IsAbstract: false } || !type.ImplementsOpenGeneric(policy))
        {
            return;
        }

        foreach (var constructor in type.InstanceConstructors.Where(static constructor => !constructor.IsImplicitlyDeclared))
        {
            foreach (var parameter in constructor.Parameters.Where(parameter => !IsLogger(parameter.Type, logger)))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    Rule,
                    parameter.Locations.IsEmpty ? type.Locations.FirstOrDefault() ?? Location.None : parameter.Locations[0],
                    type.Name,
                    parameter.Type.Name));
            }
        }
    }
}
