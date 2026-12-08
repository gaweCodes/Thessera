using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace GaWeCodes.Thessera.Analyzers;

/// <summary>
/// Flags a call to <c>RaiseEvent</c> whose event type has no case in the <c>Apply</c> of the aggregate
/// state that folds it.
/// </summary>
/// <remarks>
/// Every event, a child entity's included, is folded by the root state's <c>Apply</c>. An event that
/// changes nothing on purpose is written as an explicit <c>X =&gt; this</c> case. An <c>Apply</c> that
/// uses its parameter other than as the subject of a type test, or that negates one, is not analysed.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DomainEventWithoutApplyCaseAnalyzer : DiagnosticAnalyzer
{
    /// <summary>The diagnostic id this analyzer reports.</summary>
    public const string DiagnosticId = "THSS0011";

    private const string RaiseEventMethodName = "RaiseEvent";

    private const string ApplyMethodName = "Apply";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Raised domain event has no case in the aggregate state's Apply",
        messageFormat: "Domain event '{0}' is raised but '{1}.Apply' has no case for it; fold it there, or add " +
            "a '{0} => this' case if it leaves the state unchanged on purpose",
        category: "Thessera.Design",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Every raised domain event is folded by the root aggregate state's Apply. A type the " +
            "Apply has no case for falls through its catch-all, so the state silently ignores it.",
        customTags: WellKnownDiagnosticTags.CompilationEnd);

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
            var compilation = compilationContext.Compilation;
            var aggregateRoot = compilation.ResolveType(
                ThesseraSymbols.AggregateRootMetadataName, ThesseraSymbols.DomainAssemblyName);
            var aggregateState = compilation.ResolveType(
                ThesseraSymbols.AggregateStateMetadataName, ThesseraSymbols.DomainAssemblyName);
            var entity = compilation.ResolveType(
                ThesseraSymbols.EntityMetadataName, ThesseraSymbols.DomainAssemblyName);
            var childOwner = compilation.ResolveType(
                ThesseraSymbols.ChildOwnerMetadataName, ThesseraSymbols.DomainAssemblyName);
            var domainEventInterface = compilation.ResolveType(
                ThesseraSymbols.DomainEventInterfaceMetadataName, ThesseraSymbols.DomainAssemblyName);
            var domainEvent = compilation.ResolveType(
                ThesseraSymbols.DomainEventMetadataName, ThesseraSymbols.DomainAssemblyName);

            if (aggregateRoot is null || aggregateState is null || entity is null || childOwner is null
                || domainEventInterface is null || domainEvent is null)
            {
                return;
            }

            var collector = new Collector(
                aggregateRoot, aggregateState, entity, childOwner, domainEventInterface, domainEvent);

            compilationContext.RegisterOperationBlockAction(collector.CollectApply);
            compilationContext.RegisterOperationAction(collector.CollectRaise, OperationKind.Invocation);
            compilationContext.RegisterSymbolAction(collector.CollectOwner, SymbolKind.NamedType);
            compilationContext.RegisterCompilationEndAction(collector.Report);
        });
    }

    private sealed class Collector(
        INamedTypeSymbol aggregateRoot,
        INamedTypeSymbol aggregateState,
        INamedTypeSymbol entity,
        INamedTypeSymbol childOwner,
        INamedTypeSymbol domainEventInterface,
        INamedTypeSymbol domainEvent)
    {
        private readonly ConcurrentDictionary<IMethodSymbol, ImmutableArray<ITypeSymbol>?> _applyCases =
            new(SymbolEqualityComparer.Default);

        private readonly ConcurrentBag<(ITypeSymbol Event, ITypeSymbol State, bool FromChild, Location Location)> _raises = [];

        private readonly ConcurrentBag<(ITypeSymbol ChildState, ITypeSymbol OwnerState, bool OwnerIsRoot)> _owners = [];

        public void CollectApply(OperationBlockAnalysisContext context)
        {
            if (context.OwningSymbol is not IMethodSymbol method
                || !IsApplyOverride(method)
                || !method.ContainingType.DerivesFromOpenGeneric(aggregateState))
            {
                return;
            }

            var parameter = method.Parameters[0];
            var cases = new List<ITypeSymbol>();
            var analysable = true;

            foreach (var block in context.OperationBlocks)
            {
                foreach (var operation in block.DescendantsAndSelf())
                {
                    if (operation is IParameterReferenceOperation reference
                        && SymbolEqualityComparer.Default.Equals(reference.Parameter, parameter)
                        && !TryCollectCases(reference, cases))
                    {
                        analysable = false;
                    }
                }
            }

            _applyCases[method.OriginalDefinition] = analysable ? cases.ToImmutableArray() : null;
        }

        public void CollectRaise(OperationAnalysisContext context)
        {
            var invocation = (IInvocationOperation)context.Operation;
            var method = invocation.TargetMethod;

            if (method.Name != RaiseEventMethodName || invocation.Arguments.Length != 1)
            {
                return;
            }

            var declaringType = method.ContainingType.OriginalDefinition;
            var fromRoot = SymbolEqualityComparer.Default.Equals(declaringType, aggregateRoot);

            if (!fromRoot && !SymbolEqualityComparer.Default.Equals(declaringType, entity))
            {
                return;
            }

            var argument = invocation.Arguments[0].Value;
            var raisedType = argument is IConversionOperation conversion ? conversion.Operand.Type : argument.Type;

            if (raisedType is not INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct, IsAbstract: false }
                || method.ContainingType.TypeArguments[1] is not INamedTypeSymbol state)
            {
                return;
            }

            _raises.Add((raisedType, state, !fromRoot, argument.Syntax.GetLocation()));
        }

        public void CollectOwner(SymbolAnalysisContext context)
        {
            var type = (INamedTypeSymbol)context.Symbol;

            if (type.TypeKind != TypeKind.Class)
            {
                return;
            }

            var ownerIsRoot = true;
            var ownerBase = type.FindClosedGenericBase(aggregateRoot);

            if (ownerBase is null)
            {
                ownerIsRoot = false;
                ownerBase = type.FindClosedGenericBase(entity);
            }

            if (ownerBase is null)
            {
                return;
            }

            foreach (var candidate in type.AllInterfaces)
            {
                if (SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, childOwner))
                {
                    _owners.Add((candidate.TypeArguments[1], ownerBase.TypeArguments[1], ownerIsRoot));
                }
            }
        }

        public void Report(CompilationAnalysisContext context)
        {
            var owners = new Dictionary<ITypeSymbol, List<(ITypeSymbol State, bool IsRoot)>>(
                SymbolEqualityComparer.Default);

            foreach (var (childState, ownerState, ownerIsRoot) in _owners)
            {
                if (!owners.TryGetValue(childState, out var list))
                {
                    list = [];
                    owners[childState] = list;
                }

                list.Add((ownerState, ownerIsRoot));
            }

            foreach (var (raised, state, fromChild, location) in _raises)
            {
                var rootStates = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);

                if (fromChild)
                {
                    CollectRootStates(state, owners, rootStates, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));
                }
                else
                {
                    rootStates.Add(state);
                }

                foreach (var rootState in rootStates)
                {
                    var cases = FindApplyCases(rootState);

                    if (cases is { } known && !IsHandled(raised, known))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(Rule, location, raised.Name, rootState.Name));
                    }
                }
            }
        }

        private static void CollectRootStates(
            ITypeSymbol childState,
            Dictionary<ITypeSymbol, List<(ITypeSymbol State, bool IsRoot)>> owners,
            HashSet<ITypeSymbol> rootStates,
            HashSet<ITypeSymbol> visited)
        {
            if (!visited.Add(childState) || !owners.TryGetValue(childState, out var list))
            {
                return;
            }

            foreach (var (ownerState, isRoot) in list)
            {
                if (isRoot)
                {
                    rootStates.Add(ownerState);
                }
                else
                {
                    CollectRootStates(ownerState, owners, rootStates, visited);
                }
            }
        }

        private static bool TryCollectCases(IOperation reference, List<ITypeSymbol> cases)
        {
            var subject = reference;
            var parent = reference.Parent;

            while (parent is IConversionOperation)
            {
                subject = parent;
                parent = parent.Parent;
            }

            switch (parent)
            {
                case ISwitchExpressionOperation switchExpression when switchExpression.Value == subject:
                    return switchExpression.Arms.All(arm => TryCollectPattern(arm.Pattern, cases));

                case ISwitchOperation switchStatement when switchStatement.Value == subject:
                    return switchStatement.Cases
                        .SelectMany(section => section.Clauses)
                        .OfType<IPatternCaseClauseOperation>()
                        .All(clause => TryCollectPattern(clause.Pattern, cases));

                case IIsPatternOperation isPattern when isPattern.Value == subject:
                    return TryCollectPattern(isPattern.Pattern, cases);

                case IIsTypeOperation isType when isType.ValueOperand == subject && !isType.IsNegated:
                    cases.Add(isType.TypeOperand);
                    return true;

                default:
                    return false;
            }
        }

        private static bool TryCollectPattern(IPatternOperation pattern, List<ITypeSymbol> cases)
        {
            switch (pattern)
            {
                case IDeclarationPatternOperation { MatchedType: { } matched }:
                    cases.Add(matched);
                    return true;

                case ITypePatternOperation typePattern:
                    cases.Add(typePattern.MatchedType);
                    return true;

                case IRecursivePatternOperation { MatchedType: { } matched }:
                    cases.Add(matched);
                    return true;

                case IBinaryPatternOperation binary:
                    return TryCollectPattern(binary.LeftPattern, cases) & TryCollectPattern(binary.RightPattern, cases);

                case INegatedPatternOperation:
                    return false;

                default:
                    return true;
            }
        }

        private ImmutableArray<ITypeSymbol>? FindApplyCases(ITypeSymbol state)
        {
            for (var current = state; current is not null; current = current.BaseType)
            {
                foreach (var member in current.GetMembers(ApplyMethodName))
                {
                    if (member is IMethodSymbol method && IsApplyOverride(method))
                    {
                        return _applyCases.TryGetValue(method.OriginalDefinition, out var cases) ? cases : null;
                    }
                }
            }

            return null;
        }

        private bool IsApplyOverride(IMethodSymbol method) =>
            method is { Name: ApplyMethodName, IsOverride: true, Parameters.Length: 1 }
            && SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, domainEventInterface);

        private bool IsHandled(ITypeSymbol raised, ImmutableArray<ITypeSymbol> cases)
        {
            foreach (var handled in cases)
            {
                if (IsCatchAll(handled))
                {
                    continue;
                }

                var matches = handled switch
                {
                    ITypeParameterSymbol => true,
                    INamedTypeSymbol { TypeKind: TypeKind.Interface } contract => raised.ImplementsOrIs(contract),
                    INamedTypeSymbol type => raised.DerivesFromOrIs(type),
                    _ => false,
                };

                if (matches)
                {
                    return true;
                }
            }

            return false;
        }

        private bool IsCatchAll(ITypeSymbol type) =>
            type.SpecialType == SpecialType.System_Object
            || SymbolEqualityComparer.Default.Equals(type, domainEventInterface)
            || SymbolEqualityComparer.Default.Equals(type, domainEvent);
    }
}
