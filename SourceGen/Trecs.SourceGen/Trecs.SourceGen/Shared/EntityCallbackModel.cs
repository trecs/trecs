#nullable enable

using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Trecs.SourceGen.Performance;

namespace Trecs.SourceGen.Shared
{
    /// <summary>
    /// What <c>[OnAdded]</c> and <c>[OnRemoved]</c> say about a <c>[ForEachEntity]</c> method. A
    /// static one runs in Burst, like a job, and an instance one in C#.
    /// </summary>
    internal readonly record struct EntityCallbackModel(
        bool IsForAdded,
        bool IsForRemoved,
        int Priority,
        bool IsAutoRegistered
    )
    {
        /// <returns>Null: the method is no callback.</returns>
        public static EntityCallbackModel? Find(IMethodSymbol method)
        {
            EntityCallbackModel? callback = null;
            foreach (var attribute in PerformanceCache.GetAttributes(method))
            {
                var type = attribute.AttributeClass;
                bool isForAdded = type?.Name == TrecsAttributeNames.OnAdded;
                if (
                    !(isForAdded || type?.Name == TrecsAttributeNames.OnRemoved)
                    || !SymbolAnalyzer.IsInNamespace(
                        type!.ContainingNamespace,
                        TrecsNamespaces.Trecs
                    )
                )
                    continue;

                var found = callback ?? new(false, false, 0, IsAutoRegistered: true);
                found = isForAdded
                    ? found with
                    {
                        IsForAdded = true,
                    }
                    : found with
                    {
                        IsForRemoved = true,
                    };
                foreach (var argument in attribute.NamedArguments)
                {
                    if (argument.Key == "Priority" && argument.Value.Value is int priority)
                        found = found with { Priority = priority };
                    else if (argument.Key == "AutoRegister" && argument.Value.Value is false)
                        found = found with { IsAutoRegistered = false };
                }

                callback = found;
            }

            return callback;
        }

        public static string GetRegisterMethod(string methodName) => "Register" + methodName;

        /// <summary>The lines of the generated registration method.</summary>
        /// <param name="passThroughParameters">Each with a comma before it.</param>
        /// <param name="callbackArguments">After the groups, the priority and the events.</param>
        public IEnumerable<string> GetRegisterLines(
            string methodName,
            string modifiers,
            string passThroughParameters,
            string criteriaChain,
            string callbackArguments
        )
        {
            var events = (IsForAdded, IsForRemoved) switch
            {
                (true, true) => "EntityCallbackEvents.Added | EntityCallbackEvents.Removed",
                (true, false) => "EntityCallbackEvents.Added",
                _ => "EntityCallbackEvents.Removed",
            };
            const string groups = FromWorldEmitter.GenPrefix + "groups";
            return new[]
            {
                "/// <summary>Until the subscription is disposed, or else as long as the world lives.</summary>",
                GeneratedCodeAttributes.Line,
                $"{modifiers}EntityEventsSubscription {GetRegisterMethod(methodName)}(WorldAccessor world{passThroughParameters})",
                "{",
                $"    var {groups} = world.Query(){criteriaChain}.Groups();",
                $"    return world.RegisterCallback({groups}, {Priority}, {events}, {callbackArguments});",
                "}",
            };
        }

        /// <returns>Null: the method can be a callback.</returns>
        public string? FindError(
            IMethodSymbol method,
            bool hasCriteria,
            bool hasSets,
            bool hasPassThrough
        )
        {
            if (hasSets)
                return "iterates a set, and a callback gets all entities of its groups";

            if (!hasCriteria)
                return "has a [ForEachEntity] without tags and without MatchByComponents";

            if (!IsAutoRegistered)
                return null;

            if (hasPassThrough)
                return "has a [PassThroughArgument], so it needs AutoRegister = false and a call of its generated Register method";

            return method.ContainingType.AllInterfaces.Any(i =>
                i.Name == "ISystem" && SymbolAnalyzer.IsInNamespace(i.ContainingNamespace, "Trecs")
            )
                ? null
                : "is not in a system, so it needs AutoRegister = false and a call of its generated Register method";
        }
    }
}
