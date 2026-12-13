#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Trecs.SourceGen.Internal;
using Trecs.SourceGen.Performance;
using Trecs.SourceGen.Shared;

namespace Trecs.SourceGen
{
    /// <summary>
    /// Source generator for all <c>ISystem</c> classes and structs. Generates explicit interface
    /// implementation for <c>Ready</c> (with partial method hook), iteration-method
    /// wrappers, and the World/Shutdown wiring.
    ///
    /// <para>Pipeline shape: the transform produces a fully-precomputed
    /// <see cref="AutoSystemModel"/> (value-equatable, holds no symbols or syntax) and
    /// the terminal stage materializes diagnostics + emits source. Global-namespace
    /// name is folded in via a lightweight <see cref="IIncrementalGenerator"/> combine
    /// (a single string, value-equatable, doesn't pin the compilation).</para>
    /// </summary>
    [Generator]
    public class AutoSystemGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var hasTrecsReference = AssemblyFilterHelper.CreateTrecsReferenceCheck(context);

            var modelsRaw = context
                .SyntaxProvider.CreateSyntaxProvider(
                    predicate: static (s, _) => IsCandidate(s),
                    transform: static (ctx, _) => BuildModel(ctx)
                )
                .Where(static m => m is not null);
            var models = AssemblyFilterHelper.FilterByTrecsReference(modelsRaw, hasTrecsReference);

            // Only the global-namespace name leaves the CompilationProvider; the rest of
            // the compilation is not referenced in code generation. This stays value-
            // equatable so unrelated edits to other types do not invalidate the combine.
            var globalNsProvider = context.CompilationProvider.Select(
                static (c, _) =>
                    PerformanceCache.GetDisplayString(c.GlobalNamespace) ?? string.Empty
            );

            var withGlobalNs = models.Combine(globalNsProvider);

            context.RegisterSourceOutput(
                withGlobalNs,
                static (spc, source) => GenerateAutoSystemSource(spc, source.Left!, source.Right)
            );
        }

        private static bool IsCandidate(SyntaxNode node)
        {
            return node is ClassDeclarationSyntax or StructDeclarationSyntax
                && ((TypeDeclarationSyntax)node).BaseList is { Types.Count: > 0 };
        }

        private static AutoSystemModel? BuildModel(GeneratorSyntaxContext context)
        {
            var classDecl = (TypeDeclarationSyntax)context.Node;

            var classSymbol =
                context.SemanticModel.GetDeclaredSymbol(classDecl) as INamedTypeSymbol;
            if (classSymbol == null)
                return null;

            // Final gate: only types that implement Trecs.ISystem participate.
            bool isSystem = false;
            foreach (var i in classSymbol.AllInterfaces)
            {
                if (
                    SymbolAnalyzer.IsInNamespace(i.ContainingNamespace, "Trecs")
                    && i.Name == "ISystem"
                )
                {
                    isSystem = true;
                    break;
                }
            }
            if (!isSystem)
                return null;

            var diagnostics = new List<DiagnosticInfo>();
            var executeBurst = ResolveHookBurst(classSymbol, "Execute");
            var onReadyBurst = ResolveHookBurst(classSymbol, "OnReady");
            var onShutdownBurst = ResolveHookBurst(classSymbol, "OnShutdown");
            AutoSystemInfo? info = null;
            bool isValid;
            try
            {
                isValid = ValidateAndCollect(
                    classDecl,
                    classSymbol,
                    diagnostics,
                    context.SemanticModel,
                    executeBurst.Length + onReadyBurst.Length + onShutdownBurst.Length > 0
                        || classSymbol
                            .GetMembers()
                            .OfType<IMethodSymbol>()
                            .Any(m =>
                                WorldEventHook.FindEvents(m).Count > 0
                                && ResolveHookBurst(classSymbol, m.Name).Length > 0
                            ),
                    out info
                );
            }
            catch (Exception ex)
            {
                diagnostics.Add(
                    DiagnosticInfo.Create(
                        DiagnosticDescriptors.SourceGenerationError,
                        classDecl.GetLocation(),
                        "AutoSystem validation",
                        ex.Message
                    )
                );
                isValid = false;
                info = null;
            }

            return new AutoSystemModel(
                ClassName: classDecl.Identifier.Text,
                IsStruct: classSymbol.IsValueType,
                ExecuteBurst: executeBurst,
                OnReadyBurst: onReadyBurst,
                OnShutdownBurst: onShutdownBurst,
                HasUserBurstCompile: BurstChoice.Find(
                    classSymbol,
                    BurstChoice.BurstCompile,
                    BurstChoice.BurstNamespace
                ) != null,
                Namespace: SymbolAnalyzer.GetNamespace(classDecl),
                ContainingTypes: SymbolAnalyzer
                    .GetContainingTypeChainInfo(classSymbol)
                    .ToEquatableArray(),
                HintFileName: SymbolAnalyzer.GetSafeFileName(classSymbol, "AutoSystem"),
                TypeParameterList: classDecl.TypeParameterList?.ToString() ?? string.Empty,
                ConstraintClauses: classDecl.ConstraintClauses.Count > 0
                    ? " " + string.Join(" ", classDecl.ConstraintClauses.Select(c => c.ToString()))
                    : string.Empty,
                IsValid: isValid,
                Info: info ?? AutoSystemInfo.Empty,
                Diagnostics: diagnostics.ToEquatableArray()
            );
        }

        /// <returns>What is wrong with a Burst attribute on the method, or null.</returns>
        private static string? FindBurstAttributeProblem(
            INamedTypeSymbol system,
            IMethodSymbol method
        )
        {
            bool isHelper = IsBurstHelper(method);
            if (
                BurstChoice.Find(method, BurstChoice.BurstCompile, BurstChoice.BurstNamespace)
                != null
            )
                return isHelper
                    ? null
                    : "has [BurstCompile], which applies only to a static method that Trecs does not call: use [RunInBurst]";
            if (
                BurstChoice.Find(method, TrecsAttributeNames.RunInBurst, TrecsNamespaces.Trecs)
                == null
            )
                return null;
            if (isHelper)
                return "has [RunInBurst], which does not apply to a static method that Trecs does not call: use [BurstCompile], which makes it a Burst direct call";
            bool isHook =
                system.IsValueType
                && !method.IsStatic
                && method.Parameters.Length == 0
                && (
                    method.Name is "Execute" or "OnReady" or "OnShutdown"
                    || WorldEventHook.FindEvents(method).Count > 0
                );
            return isHook || IterationAttributeRouting.RoutesToAutoJobGenerator(method)
                ? null
                : "has [RunInBurst], which applies only to static entity callbacks, [WrapAsJob] methods, and the Execute, OnReady, OnShutdown and event hooks of a struct system";
        }

        // A static method that Trecs does not call: the system calls it.
        private static bool IsBurstHelper(IMethodSymbol method) =>
            method.IsStatic
            && method.MethodKind == MethodKind.Ordinary
            && EntityCallbackModel.Find(method) == null
            && GetIterationType(method) == null
            && !IterationAttributeRouting.HasWrapAsJobAttribute(method)
            && WorldEventHook.FindEvents(method).Count == 0;

        /// <returns>The [BurstCompile] line of the hook's entry point, or "": it runs in C#.</returns>
        private static string ResolveHookBurst(INamedTypeSymbol system, string name)
        {
            // A [ForEachEntity] or [WrapAsJob] method named Execute gets a generated Execute.
            var members = system.GetMembers(name).OfType<IMethodSymbol>().ToList();
            if (!system.IsValueType || members.Count == 0)
                return "";
            ISymbol? hook = members.FirstOrDefault(m => !m.IsStatic && m.Parameters.Length == 0);
            return BurstChoice.Resolve(hook ?? system);
        }

        private static void GenerateAutoSystemSource(
            SourceProductionContext context,
            AutoSystemModel model,
            string globalNamespaceName
        )
        {
            foreach (var diag in model.Diagnostics)
                context.ReportDiagnostic(diag.ToDiagnostic());

            if (!model.IsValid)
                return;

            try
            {
                using var _timer_ = SourceGenTimer.Time("AutoSystemGenerator.Total");
                SourceGenLogger.Log($"[AutoSystemGenerator] Processing {model.ClassName}");

                var source = ErrorRecovery.TryExecute(
                    () => GenerateSourceCode(model, globalNamespaceName),
                    context,
                    Location.None,
                    "AutoSystem code generation"
                );

                if (source != null)
                {
                    context.AddSource(model.HintFileName, source);
                    SourceGenLogger.WriteGeneratedFile(model.HintFileName, source);
                }
                else
                {
                    context.ReportDiagnostic(
                        Diagnostic.Create(
                            DiagnosticDescriptors.CouldNotResolveSymbol,
                            Location.None,
                            model.ClassName
                        )
                    );
                }
            }
            catch (Exception ex)
            {
                ErrorRecovery.ReportError(
                    context,
                    Location.None,
                    $"AutoSystem {model.ClassName}",
                    ex
                );
            }
        }

        private static bool ValidateAndCollect(
            TypeDeclarationSyntax classDec,
            INamedTypeSymbol classSymbol,
            List<DiagnosticInfo> diagnostics,
            SemanticModel semanticModel,
            bool hasBurstHook,
            out AutoSystemInfo? autoSystemInfo
        )
        {
            autoSystemInfo = null;
            bool isValid = true;
            var className = classDec.Identifier.Text;

            // Check if the class is partial
            if (!classDec.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword)))
            {
                diagnostics.Add(
                    DiagnosticInfo.Create(
                        DiagnosticDescriptors.AutoSystemMustBePartial,
                        classDec.Identifier.GetLocation(),
                        className
                    )
                );
                isValid = false;
            }

            if (classSymbol.IsValueType)
            {
                if (hasBurstHook && !classSymbol.IsUnmanagedType)
                    ReportInvalidStruct(
                        "has a field that is not unmanaged, so Burst cannot run it"
                    );
                if (classSymbol.ContainingType != null)
                    ReportInvalidStruct("is inside another type");
                if (classSymbol.IsGenericType)
                    ReportInvalidStruct("is generic");
            }

            void ReportInvalidStruct(string reason)
            {
                diagnostics.Add(
                    DiagnosticInfo.Create(
                        DiagnosticDescriptors.InvalidStructSystem,
                        classDec.Identifier.GetLocation(),
                        className,
                        reason
                    )
                );
                isValid = false;
            }

            // Find all iteration methods in the class
            var hasWrapAsJobMethodNamedExecute = false;
            var hasLoopMethod = false;
            var iterationMethods = new List<IterationMethodInfo>();
            var autoRegistered = new List<string>();
            var eventHooks = new List<WorldEventHook>();
            var hasBurstCompileHelper = false;

            foreach (var methodDecl in classDec.Members.OfType<MethodDeclarationSyntax>())
            {
                var methodSymbol = semanticModel.GetDeclaredSymbol(methodDecl) as IMethodSymbol;
                if (methodSymbol == null)
                    continue;

                var burstProblem = FindBurstAttributeProblem(classSymbol, methodSymbol);
                if (burstProblem != null)
                {
                    diagnostics.Add(
                        DiagnosticInfo.Create(
                            DiagnosticDescriptors.InvalidBurstAttribute,
                            methodDecl.Identifier.GetLocation(),
                            methodDecl.Identifier.Text,
                            burstProblem
                        )
                    );
                    isValid = false;
                }

                if (
                    burstProblem == null
                    && IsBurstHelper(methodSymbol)
                    && BurstChoice.Find(
                        methodSymbol,
                        BurstChoice.BurstCompile,
                        BurstChoice.BurstNamespace
                    ) != null
                )
                    hasBurstCompileHelper = true;

                var callback = EntityCallbackModel.Find(methodSymbol);
                if (callback != null && !IterationAttributeRouting.HasEntityFilter(methodSymbol))
                {
                    diagnostics.Add(
                        DiagnosticInfo.Create(
                            DiagnosticDescriptors.InvalidEntityCallback,
                            methodDecl.Identifier.GetLocation(),
                            methodDecl.Identifier.Text,
                            "needs a [ForEachEntity]"
                        )
                    );
                    isValid = false;
                }

                if (callback is { IsAutoRegistered: true })
                    autoRegistered.Add(methodDecl.Identifier.Text);

                var events = WorldEventHook.FindEvents(methodSymbol);
                if (events.Count > 0)
                {
                    if (WorldEventHook.FindError(methodSymbol) is { } hookError)
                    {
                        diagnostics.Add(
                            DiagnosticInfo.Create(
                                DiagnosticDescriptors.InvalidWorldEventHook,
                                methodDecl.Identifier.GetLocation(),
                                methodDecl.Identifier.Text,
                                hookError
                            )
                        );
                        isValid = false;
                    }
                    else
                    {
                        var burst = ResolveHookBurst(classSymbol, methodDecl.Identifier.Text);
                        var accessibility = SyntaxFacts.GetText(methodSymbol.DeclaredAccessibility);
                        foreach (var (name, priority, isAutoRegistered) in events)
                            eventHooks.Add(
                                new WorldEventHook(
                                    methodDecl.Identifier.Text,
                                    name,
                                    priority,
                                    isAutoRegistered,
                                    burst,
                                    accessibility
                                )
                            );
                    }
                }

                var iterationType = GetIterationType(methodSymbol);
                if (iterationType == null)
                    continue;

                if (
                    classSymbol.IsValueType
                    && !IterationAttributeRouting.RoutesToAutoJobGenerator(methodSymbol)
                )
                {
                    ReportInvalidStruct(
                        $"its method '{methodDecl.Identifier.Text}' needs a class: {(callback == null ? "make it a static [WrapAsJob] method, or write a job" : "make the callback static")}"
                    );
                    continue;
                }

                // Claimed by AutoJobGenerator, not by us.
                if (IterationAttributeRouting.RoutesToAutoJobGenerator(methodSymbol))
                {
                    if (methodDecl.Identifier.Text == "Execute")
                        hasWrapAsJobMethodNamedExecute = true;
                    continue;
                }

                var methodName = methodDecl.Identifier.Text;
                var methodLocation = LocationInfo.From(methodDecl.Identifier.GetLocation());

                if (methodSymbol.IsStatic)
                {
                    diagnostics.Add(
                        DiagnosticInfo.Create(
                            DiagnosticDescriptors.IterationMethodCannotBeStatic,
                            methodLocation,
                            methodName
                        )
                    );
                    isValid = false;
                }

                if (methodSymbol.IsAbstract)
                {
                    diagnostics.Add(
                        DiagnosticInfo.Create(
                            DiagnosticDescriptors.IterationMethodCannotBeAbstract,
                            methodLocation,
                            methodName
                        )
                    );
                    isValid = false;
                }

                var customParams = CollectCustomParams(
                    methodDecl,
                    semanticModel,
                    iterationType.Value
                );
                hasLoopMethod |= callback == null;
                // A callback runs for the entities of an event only.
                bool hasAnyAttributeCriteria =
                    callback == null && HasAnyAttributeCriteria(methodSymbol);

                // Custom params not allowed on methods named Execute
                if (customParams.Count > 0 && methodName == "Execute")
                {
                    diagnostics.Add(
                        DiagnosticInfo.Create(
                            DiagnosticDescriptors.AutoSystemMethodHasCustomParams,
                            LocationInfo.From(methodDecl.Identifier.GetLocation()),
                            methodName
                        )
                    );
                    isValid = false;
                }

                iterationMethods.Add(
                    new IterationMethodInfo(
                        MethodName: methodName,
                        Type: iterationType.Value,
                        CustomParams: customParams.ToEquatableArray(),
                        HasAnyAttributeCriteria: hasAnyAttributeCriteria
                    )
                );
            }

            // Single pass over all method members for hook detection, Execute detection,
            // and conflict signature collection.
            var hasUserDefinedExecute = false;
            var hasOnReady = false;
            var hasOnShutdown = false;
            var userDefinedMethodSignatures = new List<string>();
            foreach (var member in classSymbol.GetMembers().OfType<IMethodSymbol>())
            {
                userDefinedMethodSignatures.Add($"{member.Name}/{member.Parameters.Length}");
                if (member.Parameters.Length != 0 || member.IsStatic)
                    continue;

                hasUserDefinedExecute |= member.Name == "Execute";
                hasOnReady |= member.Name == "OnReady";
                hasOnShutdown |= member.Name == "OnShutdown";
            }

            // TRECS044: user-defined Execute() AND iteration method named Execute
            var hasIterationMethodNamedExecute = iterationMethods.Any(m =>
                m.MethodName == "Execute"
            );
            if (
                hasUserDefinedExecute
                && (hasIterationMethodNamedExecute || hasWrapAsJobMethodNamedExecute)
            )
            {
                diagnostics.Add(
                    DiagnosticInfo.Create(
                        DiagnosticDescriptors.AutoSystemExecuteConflict,
                        LocationInfo.From(classDec.Identifier.GetLocation()),
                        className
                    )
                );
                isValid = false;
            }

            var hasExecute =
                hasUserDefinedExecute
                || hasIterationMethodNamedExecute
                || hasWrapAsJobMethodNamedExecute;

            // TRECS047: a [ForEachEntity] loop that is not a callback runs only from Execute.
            if (hasLoopMethod && !hasExecute)
            {
                diagnostics.Add(
                    DiagnosticInfo.Create(
                        DiagnosticDescriptors.AutoSystemMissingExecute,
                        LocationInfo.From(classDec.Identifier.GetLocation()),
                        className
                    )
                );
                isValid = false;
            }

            if (isValid)
            {
                autoSystemInfo = new AutoSystemInfo(
                    IterationMethods: iterationMethods.ToEquatableArray(),
                    AutoRegisteredCallbacks: autoRegistered.ToEquatableArray(),
                    EventHooks: eventHooks.ToEquatableArray(),
                    HasExecute: hasExecute,
                    HasOnReady: hasOnReady,
                    HasOnShutdown: hasOnShutdown,
                    UserDefinedMethodSignatures: userDefinedMethodSignatures.ToEquatableArray(),
                    HasBurstCompileHelper: hasBurstCompileHelper
                );
            }

            return isValid;
        }

        /// <summary>
        /// Walks the method's parameter list and collects only those that need to be
        /// forwarded by the auto-system wrapper as user-visible parameters — i.e. those
        /// explicitly marked <c>[PassThroughArgument]</c>. Loop-managed and component
        /// parameters are bound by the iteration generators themselves; the wrapper just
        /// forwards customs.
        /// </summary>
        private static List<CustomParamInfo> CollectCustomParams(
            MethodDeclarationSyntax methodDecl,
            SemanticModel semanticModel,
            IterationType iterationType
        )
        {
            var customParams = new List<CustomParamInfo>();

            if (iterationType == IterationType.EntityFilterComponents)
            {
                bool readingComponents = true;
                foreach (var param in methodDecl.ParameterList.Parameters)
                {
                    var paramType =
                        param.Type != null ? semanticModel.GetTypeInfo(param.Type).Type : null;
                    if (paramType == null)
                        continue;

                    if (SymbolAnalyzer.IsLoopManagedType(paramType))
                    {
                        readingComponents = false;
                        continue;
                    }

                    bool isComponent = paramType.AllInterfaces.Any(i =>
                        i.Name == "IEntityComponent"
                    );
                    if (readingComponents && !isComponent)
                        readingComponents = false;
                    if (readingComponents && isComponent)
                        continue;

                    AddCustomParamIfMarked(param, paramType, semanticModel, customParams);
                }
            }
            else if (iterationType == IterationType.EntityFilterAspect)
            {
                var parameters = methodDecl.ParameterList.Parameters;
                // Skip the aspect (index 0) and loop-managed types; collect only explicit
                // [PassThroughArgument] params as custom.
                for (int i = 1; i < parameters.Count; i++)
                {
                    var param = parameters[i];
                    var paramType =
                        param.Type != null ? semanticModel.GetTypeInfo(param.Type).Type : null;
                    if (paramType == null)
                        continue;
                    if (SymbolAnalyzer.IsLoopManagedType(paramType))
                        continue;
                    AddCustomParamIfMarked(param, paramType, semanticModel, customParams);
                }
            }
            else if (iterationType == IterationType.RunOnce)
            {
                // RunOnce methods consume [FromSingleEntity] params via RunOnceGenerator's
                // (WorldAccessor) overload. The auto-system wrapper just forwards
                // [PassThroughArgument] params (typically none for Execute, since Execute
                // can't have customs by design).
                foreach (var param in methodDecl.ParameterList.Parameters)
                {
                    var paramType =
                        param.Type != null ? semanticModel.GetTypeInfo(param.Type).Type : null;
                    if (paramType == null)
                        continue;
                    AddCustomParamIfMarked(param, paramType, semanticModel, customParams);
                }
            }

            return customParams;
        }

        private static void AddCustomParamIfMarked(
            ParameterSyntax param,
            ITypeSymbol paramType,
            SemanticModel semanticModel,
            List<CustomParamInfo> customParams
        )
        {
            var paramSymbol = semanticModel.GetDeclaredSymbol(param);
            if (paramSymbol == null)
                return;
            if (
                !PerformanceCache.HasAttributeByName(
                    paramSymbol,
                    TrecsAttributeNames.PassThroughArgument,
                    TrecsNamespaces.Trecs
                )
            )
                return;

            var paramIsRef = param.Modifiers.Any(m => m.IsKind(SyntaxKind.RefKeyword));
            var paramIsIn = param.Modifiers.Any(m => m.IsKind(SyntaxKind.InKeyword));

            customParams.Add(
                new CustomParamInfo(
                    TypeName: PerformanceCache.GetDisplayString(paramType),
                    TypeNamespace: PerformanceCache.GetDisplayString(paramType.ContainingNamespace),
                    ParamName: param.Identifier.ToString(),
                    IsRef: paramIsRef,
                    IsIn: paramIsIn
                )
            );
        }

        // IterationType distinguishes the three code paths AutoSystemGenerator's emission
        // switches on: [ForEachEntity] aspect/components iteration, and RunOnce (methods
        // with [FromSingleEntity] parameters and no [ForEachEntity] / [WrapAsJob]). The
        // aspect-vs-components split for [ForEachEntity] is determined by the method's
        // parameter shape.
        private static IterationType? GetIterationType(IMethodSymbol methodSymbol)
        {
            if (IterationAttributeRouting.HasEntityFilter(methodSymbol))
            {
                return IterationAttributeRouting.RoutesToAspectGenerator(methodSymbol)
                    ? IterationType.EntityFilterAspect
                    : IterationType.EntityFilterComponents;
            }
            if (IterationAttributeRouting.IsRunOnceMethod(methodSymbol))
            {
                return IterationType.RunOnce;
            }
            return null;
        }

        /// <summary>
        /// Returns true when the iteration attribute has at least one criterion property
        /// (Tags/Tag/Set/MatchByComponents). Used to decide whether to generate the
        /// auto-wrapper that calls Method(__world): without any criteria there is no
        /// (WorldAccessor) overload to call.
        /// <para>
        /// RunOnce methods always have criteria (the per-parameter <c>[FromSingleEntity]</c>
        /// inline tags), so we shortcut to <c>true</c> for them.
        /// </para>
        /// </summary>
        private static bool HasAnyAttributeCriteria(IMethodSymbol methodSymbol)
        {
            if (IterationAttributeRouting.IsRunOnceMethod(methodSymbol))
                return true;

            foreach (var attr in PerformanceCache.GetAttributes(methodSymbol))
            {
                var name = attr.AttributeClass?.Name;
                if (name != TrecsAttributeNames.ForEachEntity)
                    continue;

                // C# 11 generic-attribute form: [ForEachEntity<A>] etc. Roslyn's Name
                // strips arity, so the same name-check matches generic and non-generic.
                if (
                    attr.AttributeClass is INamedTypeSymbol namedClass
                    && namedClass.TypeArguments.Length > 0
                )
                    return true;

                // Positional ctor: [ForEachEntity(typeof(A))] / [ForEachEntity(typeof(A), typeof(B))].
                foreach (var ctorArg in attr.ConstructorArguments)
                {
                    if (
                        ctorArg.Kind == TypedConstantKind.Type
                        || ctorArg.Kind == TypedConstantKind.Array
                    )
                        return true;
                }

                foreach (var namedArg in attr.NamedArguments)
                {
                    switch (namedArg.Key)
                    {
                        case "Tag":
                        case "Tags":
                        case "Set":
                        case "MatchByComponents":
                            return true;
                    }
                }
            }
            return false;
        }

        private static HashSet<string> GetRequiredNamespaces(
            string globalNamespaceName,
            AutoSystemInfo autoSystemInfo
        )
        {
            var namespaces = new HashSet<string>(CommonUsings.Namespaces) { "System" };

            foreach (var method in autoSystemInfo.IterationMethods)
            {
                foreach (var param in method.CustomParams)
                {
                    var ns = param.TypeNamespace;
                    if (
                        !string.IsNullOrEmpty(ns)
                        && ns != "System"
                        && !ns.StartsWith("System.")
                        && ns != globalNamespaceName
                    )
                    {
                        namespaces.Add(ns);
                    }
                }
            }

            return namespaces;
        }

        private static string GenerateSourceCode(AutoSystemModel model, string globalNamespaceName)
        {
            var sb = OptimizedStringBuilder.ForAspect(0);

            var requiredNamespaces = GetRequiredNamespaces(globalNamespaceName, model.Info);
            sb.AppendUsings(requiredNamespaces.ToArray());

            return sb.WrapInNamespace(
                    model.Namespace,
                    (outer) =>
                        outer.WrapInContainingTypes(
                            model.ContainingTypes.ToArray(),
                            1,
                            (builder, _) => GenerateSystem(builder, model)
                        )
                )
                .ToString();
        }

        private static void GenerateSystem(OptimizedStringBuilder builder, AutoSystemModel model)
        {
            var hasExecute = model.Info.HasExecute;
            bool isBurst = model.ExecuteBurst.Length > 0;
            bool hasBurstEntry =
                (hasExecute && isBurst)
                || (model.Info.HasOnReady && model.OnReadyBurst.Length > 0)
                || (model.Info.HasOnShutdown && model.OnShutdownBurst.Length > 0)
                || model.Info.EventHooks.Any(h => h.Burst.Length > 0)
                || model.Info.HasBurstCompileHelper;
            // Burst compiles the entries only in a [BurstCompile] type.
            if (hasBurstEntry && !model.HasUserBurstCompile)
                builder.AppendLine(1, "[Unity.Burst.BurstCompile]");
            if (model.IsStruct)
            {
                builder.AppendLine(
                    1,
                    $"partial struct {model.ClassName} : Trecs.Internal.ISystemInternal"
                );
            }
            else
            {
                builder.AppendLine(
                    1,
                    $"partial class {model.ClassName}{model.TypeParameterList} : Trecs.Internal.ISystemInternal{model.ConstraintClauses}"
                );
            }
            builder.AppendLine(1, "{");

            GenerateInitialize(builder, model);
            builder.AppendLine(2, GeneratedCodeAttributes.Line);
            builder.AppendLine(
                2,
                $"bool Trecs.Internal.ISystemInternal.HasExecute => {(hasExecute ? "true" : "false")};"
            );
            builder.AppendLine();
            if (hasExecute && isBurst)
                GenerateExecuteInBurst(builder, model.ClassName, model.ExecuteBurst);
            else if (hasExecute)
                GenerateExecuteInCSharp(builder);
            else
                GenerateNoExecute(builder);
            if (model.Info.HasOnReady && model.OnReadyBurst.Length > 0)
                GenerateHookInBurst(builder, model.ClassName, "OnReady", model.OnReadyBurst);
            if (model.Info.HasOnShutdown && model.OnShutdownBurst.Length > 0)
                GenerateHookInBurst(builder, model.ClassName, "OnShutdown", model.OnShutdownBurst);
            // A method with several event attributes gets one entry.
            foreach (
                var hook in model.Info.EventHooks.GroupBy(h => h.MethodName).Select(g => g.First())
            )
            {
                if (hook.Burst.Length > 0)
                    GenerateHookInBurst(builder, model.ClassName, hook.MethodName, hook.Burst);
            }
            GenerateWrappers(builder, model.Info, model.IsStruct);

            builder.AppendLine(1, "}");
        }

        private static void GenerateExecuteInBurst(
            OptimizedStringBuilder sb,
            string systemName,
            string burstAttribute
        )
        {
            sb.AppendLine(2, GeneratedCodeAttributes.Line);
            sb.AppendLine(2, "void Trecs.Internal.ISystemInternal.RunExecute()");
            GenerateBurstCall(sb, "Execute");
            GenerateBurstEntry(sb, systemName, "Execute", burstAttribute);
        }

        // OnReadyInBurst() for Ready(), OnShutdownInBurst() for Shutdown().
        private static void GenerateHookInBurst(
            OptimizedStringBuilder sb,
            string systemName,
            string hook,
            string burstAttribute
        )
        {
            sb.AppendLine(2, GeneratedCodeAttributes.Line);
            sb.AppendLine(2, GeneratedCodeAttributes.NeverBrowsableLine);
            sb.AppendLine(2, $"void {hook}InBurst()");
            GenerateBurstCall(sb, hook);
            GenerateBurstEntry(sb, systemName, hook, burstAttribute);
        }

        private static void GenerateBurstCall(OptimizedStringBuilder sb, string hook)
        {
            sb.AppendLine(2, "{");
            // The system itself is in a box, which the garbage collector may move.
            sb.AppendLine(3, "var system = this;");
            sb.AppendLine(3, $"{hook}InBurst(JobData.Of(ref system));");
            sb.AppendLine(3, "this = system;");
            sb.AppendLine(2, "}");
            sb.AppendLine();
        }

        private static void GenerateBurstEntry(
            OptimizedStringBuilder sb,
            string systemName,
            string hook,
            string burstAttribute
        )
        {
            sb.AppendLine(2, GeneratedCodeAttributes.Line);
            sb.AppendLine(2, GeneratedCodeAttributes.NeverBrowsableLine);
            sb.AppendLine(2, burstAttribute);
            sb.AppendLine(
                2,
                $"static void {hook}InBurst(in JobData system) => system.As<{systemName}>().{hook}();"
            );
            sb.AppendLine();
        }

        private static void GenerateExecuteInCSharp(OptimizedStringBuilder sb)
        {
            sb.AppendLine(2, GeneratedCodeAttributes.Line);
            sb.AppendLine(2, "void Trecs.Internal.ISystemInternal.RunExecute() => Execute();");
            sb.AppendLine();
        }

        private static void GenerateNoExecute(OptimizedStringBuilder sb)
        {
            sb.AppendLine(2, GeneratedCodeAttributes.Line);
            sb.AppendLine(
                2,
                "void Trecs.Internal.ISystemInternal.RunExecute() => throw new System.InvalidOperationException(\"The system has no Execute\");"
            );
            sb.AppendLine();
        }

        private static void GenerateInitialize(OptimizedStringBuilder sb, AutoSystemModel model)
        {
            var info = model.Info;
            const string worldType = "WorldAccessor";
            sb.AppendLine(2, GeneratedCodeAttributes.Line);
            sb.AppendLine(2, GeneratedCodeAttributes.NeverBrowsableLine);
            sb.AppendLine(2, $"{worldType} __world;");
            sb.AppendLine();
            sb.AppendLine(2, GeneratedCodeAttributes.Line);
            sb.AppendLine(2, $"public {worldType} World => __world;");
            sb.AppendLine();
            sb.AppendLine(2, GeneratedCodeAttributes.Line);
            sb.AppendLine(2, "WorldAccessor Trecs.Internal.ISystemInternal.World");
            sb.AppendLine(2, "{");
            sb.AppendLine(3, "get => __world;");
            sb.AppendLine(
                3,
                "set { TrecsAssert.That(!__world.IsCreated, \"World has already been set\"); __world = value; }"
            );
            sb.AppendLine(2, "}");
            sb.AppendLine();
            sb.AppendLine(2, GeneratedCodeAttributes.Line);
            var hookMethods = info
                .EventHooks.GroupBy(h => h.MethodName)
                .Select(g => g.ToList())
                .ToList();
            sb.AppendLine(2, "void Trecs.Internal.ISystemInternal.Ready()");
            sb.AppendLine(2, "{");
            if (info.HasOnReady)
                sb.AppendLine(
                    3,
                    model.OnReadyBurst.Length > 0 ? "OnReadyInBurst();" : "OnReady();"
                );
            foreach (var method in info.AutoRegisteredCallbacks)
                sb.AppendLine(3, $"{EntityCallbackModel.GetRegisterMethod(method)}(__world);");
            for (int i = 0; i < hookMethods.Count; i++)
            {
                var auto = hookMethods[i].Where(h => h.IsAutoRegistered).ToList();
                if (auto.Count == 0)
                    continue;
                if (auto.Count == 1)
                    sb.AppendLine(3, WorldEventHook.GetRegisterLines(i, auto, "").First());
                else
                {
                    sb.AppendLine(3, "{");
                    foreach (
                        var line in WorldEventHook.GetRegisterLines(
                            i,
                            auto,
                            "var __subscription = "
                        )
                    )
                        sb.AppendLine(4, line);
                    sb.AppendLine(3, "}");
                }
            }
            sb.AppendLine(2, "}");
            for (int i = 0; i < hookMethods.Count; i++)
            {
                var manual = hookMethods[i].Where(h => !h.IsAutoRegistered).ToList();
                if (manual.Count == 0)
                    continue;
                sb.AppendLine();
                sb.AppendLine(
                    2,
                    "/// <summary>Until the subscription is disposed, or else as long as the world lives.</summary>"
                );
                sb.AppendLine(2, GeneratedCodeAttributes.Line);
                sb.AppendLine(
                    2,
                    $"{manual[0].Accessibility} EntityCallbackSubscription Register{manual[0].MethodName}()"
                );
                sb.AppendLine(2, "{");
                foreach (
                    var line in WorldEventHook.GetRegisterLines(i, manual, "var __subscription = ")
                )
                    sb.AppendLine(3, line);
                sb.AppendLine(3, "return __subscription;");
                sb.AppendLine(2, "}");
            }
            sb.AppendLine();
            sb.AppendLine(2, GeneratedCodeAttributes.Line);
            sb.AppendLine(2, "void Trecs.Internal.ISystemInternal.OnWorldEvent(int hook)");
            sb.AppendLine(2, "{");
            if (hookMethods.Count > 0)
            {
                sb.AppendLine(3, "switch (hook)");
                sb.AppendLine(3, "{");
                for (int i = 0; i < hookMethods.Count; i++)
                {
                    var hook = hookMethods[i][0];
                    var call =
                        hook.Burst.Length > 0 ? hook.MethodName + "InBurst" : hook.MethodName;
                    sb.AppendLine(4, $"case {i}: {call}(); break;");
                }
                sb.AppendLine(3, "}");
            }
            sb.AppendLine(2, "}");
            sb.AppendLine();
            sb.AppendLine(2, GeneratedCodeAttributes.Line);
            sb.AppendLine(2, "void Trecs.Internal.ISystemInternal.Shutdown()");
            sb.AppendLine(2, "{");
            if (info.HasOnShutdown)
                sb.AppendLine(
                    3,
                    model.OnShutdownBurst.Length > 0 ? "OnShutdownInBurst();" : "OnShutdown();"
                );
            sb.AppendLine(2, "}");
            sb.AppendLine();
        }

        private static void GenerateWrappers(
            OptimizedStringBuilder sb,
            AutoSystemInfo info,
            bool isStruct
        )
        {
            const string world = "__world";
            // Rebuild the signature lookup as a HashSet for O(1) Contains checks during the
            // wrapper-skip decision. The model carries it as a flat EquatableArray so the
            // upstream comparison is structural; the HashSet is a terminal-stage convenience.
            var signatureSet = new HashSet<string>(info.UserDefinedMethodSignatures);

            foreach (var method in info.IterationMethods)
            {
                var wrapperParamCount = method.HasCustomParams ? method.CustomParams.Length : 0;
                var wrapperKey = $"{method.MethodName}/{wrapperParamCount}";
                if (signatureSet.Contains(wrapperKey))
                    continue;

                // No criteria on the iteration attribute → no (WorldAccessor) convenience
                // overload was generated, so the auto-wrapper would not compile. The user
                // must call the method explicitly with a builder, e.g.
                // `Method(World.Query().WithTags<X>())` from their own Execute().
                if (!method.HasAnyAttributeCriteria)
                    continue;

                var visibility = method.MethodName == "Execute" ? "public " : "";

                if (method.HasCustomParams)
                {
                    sb.AppendLine(2, GeneratedCodeAttributes.Line);
                    sb.AppendLine(
                        2,
                        $"{visibility}void {method.MethodName}({method.CustomParamsDeclaration})"
                    );
                    sb.AppendLine(2, "{");
                    sb.AppendLine(3, $"{method.MethodName}({world}, {method.CustomParamsCall});");
                    sb.AppendLine(2, "}");
                }
                else
                {
                    sb.AppendLine(2, GeneratedCodeAttributes.Line);
                    sb.AppendLine(2, $"{visibility}void {method.MethodName}()");
                    sb.AppendLine(2, "{");
                    sb.AppendLine(3, $"{method.MethodName}({world});");
                    sb.AppendLine(2, "}");
                }
                sb.AppendLine();
            }
        }
    }

    /// <summary>
    /// Pipeline-boundary model for an auto-system class. Equatable through and through —
    /// strings, bools, and <see cref="EquatableArray{T}"/> only. Symbol-walking happens
    /// in <c>BuildModel</c>; nothing past that point sees Roslyn types.
    /// </summary>
    internal sealed record AutoSystemModel(
        string ClassName,
        bool IsStruct,
        // The [BurstCompile] line of each entry point, or "": it runs in C#. Structs only.
        string ExecuteBurst,
        string OnReadyBurst,
        string OnShutdownBurst,
        bool HasUserBurstCompile,
        string Namespace,
        EquatableArray<ContainingTypeInfo> ContainingTypes,
        string HintFileName,
        string TypeParameterList,
        string ConstraintClauses,
        bool IsValid,
        AutoSystemInfo Info,
        EquatableArray<DiagnosticInfo> Diagnostics
    );

    internal enum IterationType
    {
        EntityFilterComponents,
        EntityFilterAspect,

        /// <summary>
        /// Method has one or more <c>[FromSingleEntity]</c> parameters and no other
        /// iteration attribute. <see cref="RunOnceGenerator"/> emits the
        /// <c>(WorldAccessor)</c> overload that resolves each singleton then calls
        /// the user method exactly once.
        /// </summary>
        RunOnce,
    }

    internal sealed record IterationMethodInfo(
        string MethodName,
        IterationType Type,
        EquatableArray<CustomParamInfo> CustomParams,
        bool HasAnyAttributeCriteria
    )
    {
        public bool HasCustomParams => CustomParams.Length > 0;

        public string CustomParamsDeclaration =>
            string.Join(
                ", ",
                CustomParams.Select(p =>
                    $"{(p.IsRef ? "ref " : p.IsIn ? "in " : "")}{p.TypeName} {p.ParamName}"
                )
            );

        public string CustomParamsCall =>
            string.Join(
                ", ",
                CustomParams.Select(p => $"{(p.IsRef ? "ref " : p.IsIn ? "in " : "")}{p.ParamName}")
            );
    }

    internal readonly record struct CustomParamInfo(
        string TypeName,
        string TypeNamespace,
        string ParamName,
        bool IsRef,
        bool IsIn
    );

    internal sealed record AutoSystemInfo(
        EquatableArray<IterationMethodInfo> IterationMethods,
        EquatableArray<string> AutoRegisteredCallbacks,
        EquatableArray<WorldEventHook> EventHooks,
        bool HasExecute,
        bool HasOnReady,
        bool HasOnShutdown,
        EquatableArray<string> UserDefinedMethodSignatures,
        // A static [BurstCompile] method, which needs [BurstCompile] on the system type.
        bool HasBurstCompileHelper
    )
    {
        public static readonly AutoSystemInfo Empty = new(
            EquatableArray<IterationMethodInfo>.Empty,
            EquatableArray<string>.Empty,
            EquatableArray<WorldEventHook>.Empty,
            HasExecute: false,
            HasOnReady: false,
            HasOnShutdown: false,
            UserDefinedMethodSignatures: EquatableArray<string>.Empty,
            HasBurstCompileHelper: false
        );
    }
}
