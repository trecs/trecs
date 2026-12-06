#nullable enable

using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Trecs.SourceGen.Performance;

namespace Trecs.SourceGen.Shared
{
    /// <summary>
    /// A method of a system with an attribute of a world event, such as
    /// <c>[OnSubmissionCompleted]</c>: one entry per attribute.
    /// </summary>
    /// <param name="Burst">The [BurstCompile] line of its entry point, or "": it runs in C#.</param>
    /// <param name="Accessibility">Of the method, for its generated Register method.</param>
    internal readonly record struct WorldEventHook(
        string MethodName,
        string Event,
        int Priority,
        bool IsAutoRegistered,
        string Burst,
        string Accessibility
    )
    {
        // The members of Trecs.Internal.WorldEvent that have an attribute. Shutdown has
        // ISystem.OnShutdown instead.
        static readonly string[] Events =
        {
            "SubmissionStarted",
            "SubmissionCompleted",
            "DeserializeStarted",
            "DeserializeCompleted",
            "FixedUpdateStarted",
            "FixedUpdateCompleted",
            "VariableUpdateStarted",
            "VariableUpdateCompleted",
            "InputsApplied",
        };

        /// <returns>The events of the method's attributes, with their settings.</returns>
        public static List<(string Event, int Priority, bool IsAutoRegistered)> FindEvents(
            IMethodSymbol method
        )
        {
            var found = new List<(string, int, bool)>();
            foreach (var attribute in PerformanceCache.GetAttributes(method))
            {
                var type = attribute.AttributeClass;
                if (
                    type == null
                    || !SymbolAnalyzer.IsInNamespace(
                        type.ContainingNamespace,
                        TrecsNamespaces.Trecs
                    )
                )
                    continue;

                foreach (var name in Events)
                {
                    if (type.Name != "On" + name + "Attribute")
                        continue;

                    int priority = 0;
                    bool isAutoRegistered = true;
                    foreach (var argument in attribute.NamedArguments)
                    {
                        if (argument.Key == "Priority" && argument.Value.Value is int value)
                            priority = value;
                        else if (
                            argument.Key == "AutoRegister"
                            && argument.Value.Value is bool auto
                        )
                            isAutoRegistered = auto;
                    }

                    found.Add((name, priority, isAutoRegistered));
                }
            }

            return found;
        }

        /// <summary>The lines that register <paramref name="hooks"/>, all of one method, on <c>__world</c>.</summary>
        /// <param name="index">Of the method among the hook methods of the system.</param>
        public static IEnumerable<string> GetRegisterLines(
            int index,
            IReadOnlyList<WorldEventHook> hooks,
            string subscription
        )
        {
            var first = hooks[0];
            yield return $"{subscription}__world.RegisterEventHook({index}, Trecs.Internal.WorldEvent.{first.Event}, {first.Priority});";
            for (int i = 1; i < hooks.Count; i++)
            {
                var hook = hooks[i];
                yield return $"__world.AddEventHook(__subscription, Trecs.Internal.WorldEvent.{hook.Event}, {hook.Priority});";
            }
        }

        /// <returns>Null: the method can be a hook.</returns>
        public static string? FindError(IMethodSymbol method)
        {
            if (method.IsStatic)
                return "is static: a hook runs on the system";
            if (method.Parameters.Length > 0)
                return "has parameters";
            if (!method.ReturnsVoid)
                return "returns a value";
            if (method.IsGenericMethod)
                return "is generic";
            return null;
        }
    }
}
