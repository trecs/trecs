#nullable enable

using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Trecs.SourceGen.Aspect;
using Trecs.SourceGen.Performance;

namespace Trecs.SourceGen.Shared
{
    internal enum FromWorldFieldKind
    {
        Unsupported,
        ComponentBufferRead,
        ComponentBufferWrite,
        ComponentRead,
        ComponentWrite,
        ComponentLookupRead,
        ComponentLookupWrite,
        SetCommandBuffer,
        JobSetIndices,
        JobSetRead,
        NativeFactory,
        ConcurrentWorld,
        GroupIndex,
        EntityHandleBuffer,
    }

    internal class FromWorldFieldInfo
    {
        public string FieldName { get; }
        public FromWorldFieldKind Kind { get; }
        public INamedTypeSymbol FieldType { get; }
        public ITypeSymbol? GenericArgument { get; } // null for non-generic types (ConcurrentWorld, GroupIndex)

        /// <summary>
        /// Pre-parsed aspect data, populated only for <see cref="FromWorldFieldKind.NativeFactory"/>
        /// fields. Contains the read / write component lists used to emit per-(component, group)
        /// dep tracking and lookup creation.
        /// </summary>
        public AspectAttributeData? AspectData { get; }

        /// <summary>
        /// Inline tag types from [FromWorld(Tag = ...)] or [FromWorld(Tags = ...)].
        /// Null when no inline tags — the field generates a schedule-time parameter.
        /// Non-null (even if empty list, which shouldn't happen after validation) when
        /// inline tags are present — no schedule parameter is generated.
        /// </summary>
        public List<ITypeSymbol>? InlineTagTypes { get; }

        /// <summary>
        /// [FromWorld(MatchByComponents = true)] on a lookup: every group that holds the
        /// component, no tags and no schedule parameter. Validated to exclude inline tags.
        /// </summary>
        public bool MatchByComponents { get; }

        public FromWorldFieldInfo(
            string fieldName,
            FromWorldFieldKind kind,
            INamedTypeSymbol fieldType,
            ITypeSymbol? genericArgument,
            AspectAttributeData? aspectData = null,
            List<ITypeSymbol>? inlineTagTypes = null,
            bool matchByComponents = false
        )
        {
            FieldName = fieldName;
            Kind = kind;
            FieldType = fieldType;
            GenericArgument = genericArgument;
            AspectData = aspectData;
            InlineTagTypes = inlineTagTypes;
            MatchByComponents = matchByComponents;
        }
    }

    /// <summary>
    /// Per-field rendering helper for [FromWorld] field emission. Bundles every name
    /// and shape decision (schedule param, hoisted local, generic arg display) so the
    /// emitter doesn't have to recompute them per call site.
    /// </summary>
    internal class FromWorldFieldEmit
    {
        public FromWorldFieldKind Kind { get; }
        public string FieldName { get; }
        public string GenericArgDisplay { get; } // "" for non-generic types
        public ITypeSymbol? GenericArgSymbol { get; } // null for non-generic types
        public AspectAttributeData? AspectData { get; }
        public bool HasScheduleParam { get; }
        public string ScheduleParamType { get; } // "" when HasScheduleParam is false
        public string ScheduleParamName { get; } // "" when HasScheduleParam is false
        public bool IsOptionalParam { get; } // true when inline tags make the param optional (TagSet? = null)
        public bool NeedsHoistedSingleGroup { get; }
        public bool NeedsHoistedGroups { get; }
        public string HoistedSingleGroupLocal { get; }
        public string HoistedGroupsLocal { get; }

        /// <summary>
        /// The inline TagSet expression (e.g. "TagSet&lt;Fish&gt;.Value"), or "" when no inline tags.
        /// Used in EmitFromWorldHoistedSetup to combine with optional runtime tags.
        /// </summary>
        public string InlineTagSetExpression { get; }

        /// <summary>
        /// The expression that resolves to the final TagSet for this field's group(s).
        /// For fields with inline tags, this is a local variable that holds the combined result.
        /// For runtime-only fields, this is the schedule parameter name.
        /// Empty for fields that don't use TagSets (ComponentRead/Write, SetCommandBuffer, JobSetRead).
        /// </summary>
        public string TagSetExpression { get; }

        FromWorldFieldEmit(
            FromWorldFieldKind kind,
            string fieldName,
            string genericArgDisplay,
            ITypeSymbol? genericArgSymbol,
            AspectAttributeData? aspectData,
            bool hasScheduleParam,
            string scheduleParamType,
            string scheduleParamName,
            bool isOptionalParam,
            bool needsHoistedSingleGroup,
            bool needsHoistedGroups,
            string inlineTagSetExpression,
            string tagSetExpression
        )
        {
            Kind = kind;
            FieldName = fieldName;
            GenericArgDisplay = genericArgDisplay;
            GenericArgSymbol = genericArgSymbol;
            AspectData = aspectData;
            HasScheduleParam = hasScheduleParam;
            ScheduleParamType = scheduleParamType;
            ScheduleParamName = scheduleParamName;
            IsOptionalParam = isOptionalParam;
            NeedsHoistedSingleGroup = needsHoistedSingleGroup;
            NeedsHoistedGroups = needsHoistedGroups;
            HoistedSingleGroupLocal = needsHoistedSingleGroup
                ? FromWorldEmitter.GenPrefix + LowerFirst(fieldName) + "_group"
                : "";
            HoistedGroupsLocal = needsHoistedGroups
                ? FromWorldEmitter.GenPrefix + LowerFirst(fieldName) + "_groups"
                : "";
            InlineTagSetExpression = inlineTagSetExpression;
            TagSetExpression = tagSetExpression;
        }

        /// <summary>
        /// Builds a TagSet&lt;T1, T2, ...&gt;.Value expression from inline tag type symbols.
        /// </summary>
        static string BuildInlineTagSetExpression(List<ITypeSymbol> tagTypes)
        {
            var typeArgs = string.Join(
                ", ",
                tagTypes.Select(t => PerformanceCache.GetDisplayString(t))
            );
            return $"TagSet<{typeArgs}>.Value";
        }

        public static FromWorldFieldEmit Build(
            FromWorldFieldInfo info,
            bool suppressScheduleParam = false
        )
        {
            var result = BuildCore(info);
            if (suppressScheduleParam && result.HasScheduleParam)
            {
                return new FromWorldFieldEmit(
                    result.Kind,
                    result.FieldName,
                    result.GenericArgDisplay,
                    result.GenericArgSymbol,
                    result.AspectData,
                    hasScheduleParam: false,
                    scheduleParamType: "",
                    scheduleParamName: "",
                    isOptionalParam: false,
                    result.NeedsHoistedSingleGroup,
                    result.NeedsHoistedGroups,
                    result.InlineTagSetExpression,
                    result.TagSetExpression
                );
            }
            return result;
        }

        static FromWorldFieldEmit BuildCore(FromWorldFieldInfo info)
        {
            var t =
                info.GenericArgument != null
                    ? PerformanceCache.GetDisplayString(info.GenericArgument)
                    : "";
            var sym = info.GenericArgument;
            var lower = LowerFirst(info.FieldName);
            var hasInlineTags = info.InlineTagTypes != null;
            var inlineExpr = hasInlineTags ? BuildInlineTagSetExpression(info.InlineTagTypes!) : "";
            // When inline tags are present, the resolved TagSet is computed in a
            // local variable by EmitFromWorldHoistedSetup (combining inline + optional
            // runtime tags). Otherwise it's just the schedule param name.
            var resolvedTagsLocal = hasInlineTags
                ? FromWorldEmitter.GenPrefix + lower + "_tags"
                : lower + "Tags";
            switch (info.Kind)
            {
                case FromWorldFieldKind.ComponentBufferRead:
                case FromWorldFieldKind.ComponentBufferWrite:
                    return new(
                        info.Kind,
                        info.FieldName,
                        t,
                        sym,
                        info.AspectData,
                        hasScheduleParam: true,
                        scheduleParamType: hasInlineTags ? "TagSet?" : "TagSet",
                        scheduleParamName: lower + "Tags",
                        isOptionalParam: hasInlineTags,
                        needsHoistedSingleGroup: true,
                        needsHoistedGroups: false,
                        inlineTagSetExpression: inlineExpr,
                        tagSetExpression: resolvedTagsLocal
                    );
                case FromWorldFieldKind.ComponentRead:
                case FromWorldFieldKind.ComponentWrite:
                    // Always requires a schedule param (EntityIndex, not TagSet).
                    // Inline tags are rejected by ScanFromWorldFields (TRECS082).
                    return new(
                        info.Kind,
                        info.FieldName,
                        t,
                        sym,
                        info.AspectData,
                        hasScheduleParam: true,
                        scheduleParamType: "EntityIndex",
                        scheduleParamName: lower + "Index",
                        isOptionalParam: false,
                        needsHoistedSingleGroup: false,
                        needsHoistedGroups: false,
                        inlineTagSetExpression: "",
                        tagSetExpression: ""
                    );
                case FromWorldFieldKind.ComponentLookupRead:
                case FromWorldFieldKind.ComponentLookupWrite:
                    // TagSet.Null matches every group, so GetGroupsWithTagsAndComponents keeps
                    // its cached path: GetGroupsWithComponents builds a type list per call.
                    if (info.MatchByComponents)
                        return new(
                            info.Kind,
                            info.FieldName,
                            t,
                            sym,
                            info.AspectData,
                            hasScheduleParam: false,
                            scheduleParamType: "",
                            scheduleParamName: "",
                            isOptionalParam: false,
                            needsHoistedSingleGroup: false,
                            needsHoistedGroups: true,
                            inlineTagSetExpression: "TagSet.Null",
                            tagSetExpression: FromWorldEmitter.GenPrefix + lower + "_tags"
                        );
                    return new(
                        info.Kind,
                        info.FieldName,
                        t,
                        sym,
                        info.AspectData,
                        hasScheduleParam: true,
                        scheduleParamType: hasInlineTags ? "TagSet?" : "TagSet",
                        scheduleParamName: lower + "Tags",
                        isOptionalParam: hasInlineTags,
                        needsHoistedSingleGroup: false,
                        needsHoistedGroups: true,
                        inlineTagSetExpression: inlineExpr,
                        tagSetExpression: resolvedTagsLocal
                    );
                case FromWorldFieldKind.NativeFactory:
                    // NativeFactory needs hoisted groups for creating lookups + dep tracking.
                    // GenericArgDisplay is "" (non-generic); the field type display is used instead.
                    return new(
                        info.Kind,
                        info.FieldName,
                        PerformanceCache.GetDisplayString(info.FieldType),
                        sym,
                        info.AspectData,
                        hasScheduleParam: true,
                        scheduleParamType: hasInlineTags ? "TagSet?" : "TagSet",
                        scheduleParamName: lower + "Tags",
                        isOptionalParam: hasInlineTags,
                        needsHoistedSingleGroup: false,
                        needsHoistedGroups: true,
                        inlineTagSetExpression: inlineExpr,
                        tagSetExpression: resolvedTagsLocal
                    );
                case FromWorldFieldKind.JobSetIndices:
                    return new(
                        info.Kind,
                        info.FieldName,
                        t,
                        sym,
                        info.AspectData,
                        hasScheduleParam: true,
                        scheduleParamType: hasInlineTags ? "TagSet?" : "TagSet",
                        scheduleParamName: lower + "Tags",
                        isOptionalParam: hasInlineTags,
                        needsHoistedSingleGroup: true,
                        needsHoistedGroups: false,
                        inlineTagSetExpression: inlineExpr,
                        tagSetExpression: resolvedTagsLocal
                    );
                case FromWorldFieldKind.SetCommandBuffer:
                    // No schedule param: set type is on the field's generic arg, the writer
                    // is constructed unconditionally from the world.
                    return new(
                        info.Kind,
                        info.FieldName,
                        t,
                        sym,
                        info.AspectData,
                        hasScheduleParam: false,
                        scheduleParamType: "",
                        scheduleParamName: "",
                        isOptionalParam: false,
                        needsHoistedSingleGroup: false,
                        needsHoistedGroups: false,
                        inlineTagSetExpression: "",
                        tagSetExpression: ""
                    );
                case FromWorldFieldKind.JobSetRead:
                    // No schedule param: set type is on the field's generic arg.
                    // Read-only lookup constructed from the set's entriesPerGroup.
                    return new(
                        info.Kind,
                        info.FieldName,
                        t,
                        sym,
                        info.AspectData,
                        hasScheduleParam: false,
                        scheduleParamType: "",
                        scheduleParamName: "",
                        isOptionalParam: false,
                        needsHoistedSingleGroup: false,
                        needsHoistedGroups: false,
                        inlineTagSetExpression: "",
                        tagSetExpression: ""
                    );
                case FromWorldFieldKind.ConcurrentWorld:
                    // No schedule param, no groups, no deps, no tracking.
                    // Emits: __trecs_job.{field} = __trecs_world.ToConcurrent();
                    return new(
                        info.Kind,
                        info.FieldName,
                        t,
                        sym,
                        info.AspectData,
                        hasScheduleParam: false,
                        scheduleParamType: "",
                        scheduleParamName: "",
                        isOptionalParam: false,
                        needsHoistedSingleGroup: false,
                        needsHoistedGroups: false,
                        inlineTagSetExpression: "",
                        tagSetExpression: ""
                    );
                case FromWorldFieldKind.GroupIndex:
                    // GroupIndex resolves to a single group via GetSingleGroupWithTags.
                    // With inline tags: optional TagSet? schedule parameter.
                    // Without inline tags: mandatory TagSet schedule parameter.
                    return new(
                        info.Kind,
                        info.FieldName,
                        t,
                        sym,
                        info.AspectData,
                        hasScheduleParam: true,
                        scheduleParamType: hasInlineTags ? "TagSet?" : "TagSet",
                        scheduleParamName: lower + "Tags",
                        isOptionalParam: hasInlineTags,
                        needsHoistedSingleGroup: true,
                        needsHoistedGroups: false,
                        inlineTagSetExpression: inlineExpr,
                        tagSetExpression: resolvedTagsLocal
                    );
                case FromWorldFieldKind.EntityHandleBuffer:
                    // Resolves to a single group's entity handle buffer.
                    // Same tag resolution pattern as GroupIndex/ComponentBuffer.
                    return new(
                        info.Kind,
                        info.FieldName,
                        t,
                        sym,
                        info.AspectData,
                        hasScheduleParam: true,
                        scheduleParamType: hasInlineTags ? "TagSet?" : "TagSet",
                        scheduleParamName: lower + "Tags",
                        isOptionalParam: hasInlineTags,
                        needsHoistedSingleGroup: true,
                        needsHoistedGroups: false,
                        inlineTagSetExpression: inlineExpr,
                        tagSetExpression: resolvedTagsLocal
                    );
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(info));
            }
        }

        internal static string LowerFirst(string s)
        {
            if (string.IsNullOrEmpty(s))
                return s;
            return char.ToLower(s[0]) + s.Substring(1);
        }
    }

    /// <summary>
    /// Classifies [FromWorld]-decorated field types into <see cref="FromWorldFieldKind"/>.
    /// </summary>
    internal static class FromWorldClassifier
    {
        public static bool ReadMatchByComponents(AttributeData attribute)
        {
            foreach (var arg in attribute.NamedArguments)
                if (arg.Key == "MatchByComponents" && arg.Value.Value is bool value)
                    return value;
            return false;
        }

        public static bool IsLookup(FromWorldFieldKind kind) =>
            kind == FromWorldFieldKind.ComponentLookupRead
            || kind == FromWorldFieldKind.ComponentLookupWrite;

        public static FromWorldFieldKind Classify(INamedTypeSymbol typeSymbol)
        {
            // Source-gen-emitted NativeFactory nested struct inside an IAspect. These live
            // in the user's namespace (not Trecs), so check before the namespace gate.
            if (
                typeSymbol.Name == "NativeFactory"
                && typeSymbol.ContainingType != null
                && typeSymbol.ContainingType.AllInterfaces.Any(i => i.Name == "IAspect")
            )
            {
                return FromWorldFieldKind.NativeFactory;
            }

            // Namespace must be `Trecs`. Without this check, a user type with a colliding
            // name (e.g. `MyApp.ComponentBufferRead`) would be misclassified.
            var ns = PerformanceCache.GetDisplayString(typeSymbol.ContainingNamespace);
            if (ns != TrecsNamespaces.Trecs)
                return FromWorldFieldKind.Unsupported;

            // Non-generic types.
            if (!typeSymbol.IsGenericType)
            {
                return typeSymbol.Name switch
                {
                    "ConcurrentWorld" => FromWorldFieldKind.ConcurrentWorld,
                    "GroupIndex" => FromWorldFieldKind.GroupIndex,
                    "EntityHandleBuffer" => FromWorldFieldKind.EntityHandleBuffer,
                    _ => FromWorldFieldKind.Unsupported,
                };
            }

            // All remaining supported field types are generic on exactly one type parameter.
            if (typeSymbol.TypeArguments.Length != 1)
                return FromWorldFieldKind.Unsupported;

            return typeSymbol.Name switch
            {
                "ComponentBufferRead" => FromWorldFieldKind.ComponentBufferRead,
                "ComponentBufferWrite" => FromWorldFieldKind.ComponentBufferWrite,
                "ComponentRead" => FromWorldFieldKind.ComponentRead,
                "ComponentWrite" => FromWorldFieldKind.ComponentWrite,
                "ComponentLookupRead" => FromWorldFieldKind.ComponentLookupRead,
                "ComponentLookupWrite" => FromWorldFieldKind.ComponentLookupWrite,
                "SetCommandBuffer" => FromWorldFieldKind.SetCommandBuffer,
                "JobSetIndices" => FromWorldFieldKind.JobSetIndices,
                "JobSetRead" => FromWorldFieldKind.JobSetRead,
                _ => FromWorldFieldKind.Unsupported,
            };
        }
    }
}
