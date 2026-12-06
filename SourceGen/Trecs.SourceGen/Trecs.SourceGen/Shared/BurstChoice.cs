#nullable enable

using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Trecs.SourceGen.Performance;

namespace Trecs.SourceGen.Shared
{
    /// <summary>
    /// Whether code that Trecs generates an entry point for runs in Burst. The nearest
    /// <c>[RunInBurst]</c> decides, from the symbol out through its containing types. A
    /// <c>[BurstCompile]</c> on a type puts it in Burst too. Else the BurstByDefault setting of
    /// the assembly decides.
    /// </summary>
    internal static class BurstChoice
    {
        public const string BurstCompile = "BurstCompileAttribute";
        public const string BurstNamespace = "Unity.Burst";

        /// <returns>The <c>[BurstCompile]</c> line for the entry point, or "" for C#.</returns>
        public static string Resolve(ISymbol symbol)
        {
            for (var s = symbol; s != null; s = s.ContainingType)
            {
                var run = Find(s, TrecsAttributeNames.RunInBurst, TrecsNamespaces.Trecs);
                if (run != null)
                {
                    bool enabled =
                        run.ConstructorArguments.Length == 0
                        || run.ConstructorArguments[0].Value is true;
                    return enabled ? Format(run, withConstructorArguments: false) : "";
                }
                if (s is INamedTypeSymbol)
                {
                    var burst = Find(s, BurstCompile, BurstNamespace);
                    if (burst != null)
                        return Format(burst, withConstructorArguments: true);
                }
            }
            return SourceGenSettingsProvider.IsBurstByDefault(symbol.ContainingAssembly)
                ? "[Unity.Burst.BurstCompile]"
                : "";
        }

        public static AttributeData? Find(ISymbol symbol, string name, string ns)
        {
            foreach (var attr in symbol.GetAttributes())
            {
                var type = attr.AttributeClass;
                if (
                    type?.Name == name
                    && type.ContainingNamespace != null
                    && PerformanceCache.GetDisplayString(type.ContainingNamespace) == ns
                )
                    return attr;
            }
            return null;
        }

        // Enums, bools and numbers: what the Burst options take.
        static string FormatValue(TypedConstant value) =>
            value.Kind == TypedConstantKind.Enum
                ? $"({value.Type!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}){value.Value}"
            : value.Value is bool b ? (b ? "true" : "false")
            : System.Convert.ToString(
                value.Value,
                System.Globalization.CultureInfo.InvariantCulture
            ) ?? "null";

        // The options of RunInBurst have the names of the BurstCompile options.
        static string Format(AttributeData attr, bool withConstructorArguments)
        {
            var args = new List<string>();
            if (withConstructorArguments)
                args.AddRange(attr.ConstructorArguments.Select(FormatValue));
            args.AddRange(attr.NamedArguments.Select(a => $"{a.Key} = {FormatValue(a.Value)}"));
            return args.Count == 0
                ? "[Unity.Burst.BurstCompile]"
                : $"[Unity.Burst.BurstCompile({string.Join(", ", args)})]";
        }
    }
}
