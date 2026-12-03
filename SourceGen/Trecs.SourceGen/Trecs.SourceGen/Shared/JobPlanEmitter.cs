#nullable enable

using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trecs.SourceGen.Performance;

namespace Trecs.SourceGen.Shared
{
    /// <summary>
    /// Emits schedule overloads that go through a <c>JobPlan</c>: the generated code names the
    /// fields to fill once per accessor, and one Burst function then does each schedule.
    /// </summary>
    internal static class JobPlanEmitter
    {
        const string GenPrefix = FromWorldEmitter.GenPrefix;
        const string JobFieldPrefix = FromWorldEmitter.JobFieldPrefix;

        /// <summary>
        /// What a plan fills. A field of another kind gets its value anew in each schedule, such
        /// as one that points at the entity of a schedule parameter.
        /// </summary>
        internal static bool CanPlan(in JobModel model) =>
            model.FromWorldFields.All(f => CanPlan(f.Kind))
            && model.FromSingleEntityFields.All(f => !f.IsAspect);

        internal static bool CanPlan(FromWorldFieldKind kind) => GetMethod(kind) != null;

        static string? GetMethod(FromWorldFieldKind kind) =>
            kind switch
            {
                FromWorldFieldKind.NativeComponentBufferRead => "BufferRead",
                FromWorldFieldKind.NativeComponentBufferWrite => "BufferWrite",
                FromWorldFieldKind.NativeComponentLookupRead => "LookupRead",
                FromWorldFieldKind.NativeComponentLookupWrite => "LookupWrite",
                FromWorldFieldKind.NativeEntityHandleBuffer => "Handles",
                FromWorldFieldKind.GroupIndex => "Group",
                FromWorldFieldKind.NativeWorldAccessor => "World",
                _ => null,
            };

        // ─── Iteration jobs ─────────────────────────────────────────────────────

        /// <summary>The overload for the query of the job's own attributes.</summary>
        internal static void EmitWorldOverload(
            StringBuilder sb,
            in JobModel model,
            string ind,
            string signature
        )
        {
            var tagParams = GetTagParams(model);
            sb.AppendLine($"{ind}{GeneratedCodeAttributes.Line}");
            sb.AppendLine($"{ind}{signature}");
            sb.AppendLine($"{ind}{{");
            string body = ind + "    ";
            if (HasDefaultTags(tagParams))
            {
                body = EmitDefaultCondition(sb, body, tagParams);
                EmitDefaultPlan(
                    sb,
                    body,
                    model,
                    tagParams,
                    $"world.Query(){model.AttributeCriteriaChain}.Groups()"
                );
                EmitScheduleGroups(sb, body, "world");
                body = EndDefaultCondition(sb, ind, tagParams);
                if (tagParams.Count == 0)
                {
                    sb.AppendLine($"{ind}}}");
                    return;
                }
            }

            var args = new List<string> { "world.Query()" };
            args.AddRange(tagParams.Select(p => p.ScheduleParamName));
            args.Add("extraDeps");
            args.Add("innerloopBatchCount");
            sb.AppendLine($"{body}return ScheduleParallel({string.Join(", ", args)});");
            sb.AppendLine($"{ind}}}");
        }

        /// <summary>The body of the overload for a query of the caller.</summary>
        internal static void EmitQueryBody(StringBuilder sb, in JobModel model, string ind)
        {
            string body = ind + "    ";
            sb.AppendLine($"{ind}{{");
            sb.AppendLine($"{body}var {GenPrefix}builder = builder{model.AttributeCriteriaChain};");
            sb.AppendLine(
                $"{body}TrecsDebugAssert.That({GenPrefix}builder.HasAnyCriteria, \"{model.StructName}.ScheduleParallel requires query criteria — pass a builder with at least one tag or component constraint, or specify Tags/MatchByComponents on the [EntityFilter] attribute.\");"
            );
            sb.AppendLine($"{body}var {GenPrefix}world = {GenPrefix}builder.World;");
            sb.AppendLine($"{body}var {GenPrefix}groups = {GenPrefix}builder.Groups();");
            EmitVariantPlan(sb, body, model, $"{GenPrefix}world", $"{GenPrefix}groups");
            EmitScheduleGroups(sb, body, $"{GenPrefix}world");
            sb.AppendLine($"{ind}}}");
        }

        static void EmitScheduleGroups(StringBuilder sb, string body, string world)
        {
            sb.AppendLine($"{body}var {GenPrefix}job = this;");
            sb.AppendLine(
                $"{body}return {GenPrefix}plan.ScheduleGroups({world}, ref {GenPrefix}job, innerloopBatchCount, extraDeps);"
            );
        }

        // ─── Custom jobs ────────────────────────────────────────────────────────

        /// <param name="scheduleCall">The method of the plan, up to the job argument.</param>
        /// <param name="scheduleArgs">What goes between the job and the dependency.</param>
        internal static void EmitCustomBody(
            StringBuilder sb,
            in JobModel model,
            string ind,
            string? earlyOutCondition,
            string scheduleMethod,
            string scheduleArgs
        )
        {
            var tagParams = GetTagParams(model);
            string body = ind + "    ";
            sb.AppendLine($"{ind}{{");
            if (earlyOutCondition != null)
            {
                sb.AppendLine($"{body}if ({earlyOutCondition}) return extraDeps;");
            }

            sb.AppendLine($"{body}JobPlanHandle {GenPrefix}plan;");
            sb.AppendLine($"{body}var {GenPrefix}job = this;");
            var call =
                $"return {GenPrefix}plan.{scheduleMethod}(world, ref {GenPrefix}job, {scheduleArgs}extraDeps);";
            if (HasDefaultTags(tagParams))
            {
                body = EmitDefaultCondition(sb, body, tagParams);
                EmitDefaultPlan(sb, body, model, tagParams, groups: null, isDeclared: true);
                sb.AppendLine($"{body}{call}");
                body = EndDefaultCondition(sb, ind, tagParams);
                if (tagParams.Count == 0)
                {
                    sb.AppendLine($"{ind}}}");
                    return;
                }
            }

            EmitVariantPlan(sb, body, model, "world", groups: null, isDeclared: true);
            sb.AppendLine($"{body}{call}");
            sb.AppendLine($"{ind}}}");
        }

        // ─── Plan lookup ────────────────────────────────────────────────────────

        static List<FromWorldFieldEmitModel> GetTagParams(in JobModel model) =>
            model
                .FromWorldFields.Where(f => f.HasScheduleParam)
                // As the overloads declare them: optional ones last.
                .OrderBy(f => f.IsOptionalParam)
                .ToList();

        static bool HasDefaultTags(List<FromWorldFieldEmitModel> tagParams) =>
            tagParams.All(p => p.IsOptionalParam);

        static string EmitDefaultCondition(
            StringBuilder sb,
            string body,
            List<FromWorldFieldEmitModel> tagParams
        )
        {
            if (tagParams.Count == 0)
            {
                return body;
            }

            var conditions = tagParams.Select(p => $"{p.ScheduleParamName} == null");
            sb.AppendLine($"{body}if ({string.Join(" && ", conditions)})");
            sb.AppendLine($"{body}{{");
            return body + "    ";
        }

        static string EndDefaultCondition(
            StringBuilder sb,
            string ind,
            List<FromWorldFieldEmitModel> tagParams
        )
        {
            string body = ind + "    ";
            if (tagParams.Count > 0)
            {
                sb.AppendLine($"{body}}}");
            }

            return body;
        }

        static void EmitDefaultPlan(
            StringBuilder sb,
            string body,
            in JobModel model,
            List<FromWorldFieldEmitModel> tagParams,
            string? groups,
            bool isDeclared = false
        )
        {
            var declaration = isDeclared ? "" : "var ";
            sb.AppendLine(
                $"{body}{declaration}{GenPrefix}plan = world.GetJobPlan<{model.StructName}>();"
            );
            sb.AppendLine($"{body}if (!{GenPrefix}plan.IsCreated)");
            sb.AppendLine($"{body}{{");
            EmitCreatePlanCall(
                sb,
                body + "    ",
                "world",
                groups,
                tagParams.Select(p => p.InlineTagSetExpression)
            );
            sb.AppendLine($"{body}    world.SetJobPlan<{model.StructName}>({GenPrefix}plan);");
            sb.AppendLine($"{body}}}");
        }

        static void EmitVariantPlan(
            StringBuilder sb,
            string body,
            in JobModel model,
            string world,
            string? groups,
            bool isDeclared = false
        )
        {
            var tagParams = GetTagParams(model);
            foreach (var p in tagParams)
            {
                if (p.IsOptionalParam)
                {
                    sb.AppendLine(
                        $"{body}var {p.TagSetExpression} = {p.ScheduleParamName} == null ? {p.InlineTagSetExpression} : {p.InlineTagSetExpression}.CombineWith({p.ScheduleParamName}.Value);"
                    );
                }
            }

            var tags = string.Join(", ", tagParams.Select(p => p.TagSetExpression));
            var span = tagParams.Count == 0 ? "default" : $"stackalloc TagSet[] {{ {tags} }}";
            sb.AppendLine($"{body}System.ReadOnlySpan<TagSet> {GenPrefix}tagKey = {span};");

            var declaration = isDeclared ? "" : "var ";
            var key = $"{groups ?? "default"}, {GenPrefix}tagKey";
            sb.AppendLine(
                $"{body}{declaration}{GenPrefix}plan = {world}.GetJobPlan<{model.StructName}>({key});"
            );
            sb.AppendLine($"{body}if (!{GenPrefix}plan.IsCreated)");
            sb.AppendLine($"{body}{{");
            EmitCreatePlanCall(
                sb,
                body + "    ",
                world,
                groups,
                tagParams.Select(p => p.TagSetExpression)
            );
            sb.AppendLine(
                $"{body}    {world}.SetJobPlan<{model.StructName}>({key}, {GenPrefix}plan);"
            );
            sb.AppendLine($"{body}}}");
        }

        static void EmitCreatePlanCall(
            StringBuilder sb,
            string body,
            string world,
            string? groups,
            IEnumerable<string> tags
        )
        {
            var args = new List<string> { world };
            if (groups != null)
            {
                args.Add(groups);
            }

            args.AddRange(tags);
            sb.AppendLine(
                $"{body}{GenPrefix}plan = {JobFieldPrefix}CreatePlan({string.Join(", ", args)});"
            );
        }

        // ─── Plan creation ──────────────────────────────────────────────────────

        internal static void EmitCreatePlan(
            StringBuilder sb,
            in JobModel model,
            string ind,
            string buildMethod
        )
        {
            bool isIteration = model.Kind is JobIterationKind.Aspect or JobIterationKind.Components;
            EmitCreatePlan(
                sb,
                ind,
                model.StructName,
                isIteration,
                GetTagParams(model),
                isIteration
                    ? GetIterationFills(
                        model.IterationBuffers,
                        model.NeedsGroupField,
                        model.NeedsGlobalIndexOffset,
                        model.NeedsEntityHandleBuffer
                    )
                    : new List<string>(),
                model.FromWorldFields,
                model.FromSingleEntityFields.Select(f =>
                    GetSingleFill(f.FieldName, f.IsRef, f.TagTypeDisplays)
                ),
                $"{buildMethod}<{model.StructName}>"
            );
        }

        /// <param name="tagParams">What the schedule call passes tags for.</param>
        /// <param name="iterationFills">Calls on the plan builder, as are the single fills.</param>
        internal static void EmitCreatePlan(
            StringBuilder sb,
            string ind,
            string jobType,
            bool isIteration,
            IEnumerable<FromWorldFieldEmitModel> tagParams,
            IEnumerable<string> iterationFills,
            IEnumerable<FromWorldFieldEmitModel> worldFields,
            IEnumerable<string> singleFills,
            string buildMethod
        )
        {
            var parameters = new List<string> { "WorldAccessor world" };
            if (isIteration)
            {
                parameters.Add(
                    $"global::Trecs.Collections.ReadOnlyList<GroupIndex> {GenPrefix}groups"
                );
            }

            parameters.AddRange(tagParams.Select(p => $"TagSet {p.TagSetExpression}"));

            sb.AppendLine($"{ind}{GeneratedCodeAttributes.Line}");
            sb.AppendLine(
                $"{ind}internal static JobPlanHandle {JobFieldPrefix}CreatePlan({string.Join(", ", parameters)})"
            );
            sb.AppendLine($"{ind}{{");
            string body = ind + "    ";
            sb.AppendLine($"{body}{jobType} {GenPrefix}job = default;");
            var groupsArg = isIteration ? $", {GenPrefix}groups" : "";
            sb.AppendLine(
                $"{body}var {GenPrefix}plan = JobPlanBuilder.Create(world, \"{jobType}\"{groupsArg});"
            );

            var worldFills = worldFields.Select(f =>
                GetFill(
                    GetMethod(f.Kind)!,
                    f.FieldName,
                    f.HasScheduleParam ? f.TagSetExpression : f.InlineTagSetExpression
                )
            );
            foreach (var fill in iterationFills.Concat(worldFills).Concat(singleFills))
            {
                sb.AppendLine($"{body}{GenPrefix}plan.{fill};");
            }

            sb.AppendLine($"{body}return {GenPrefix}plan.{buildMethod}();");
            sb.AppendLine($"{ind}}}");
        }

        internal static List<string> GetIterationFills(
            IReadOnlyList<(string TypeDisplay, bool ReadOnly)> buffers,
            bool needsGroup,
            bool needsGlobalIndexOffset,
            bool needsEntityHandles
        )
        {
            var fills = new List<string>();
            for (int i = 0; i < buffers.Count; i++)
            {
                var method = buffers[i].ReadOnly ? "IterationRead" : "IterationWrite";
                fills.Add(GetFill(method, $"{JobFieldPrefix}buf{i}"));
            }

            if (needsGroup)
                fills.Add(GetFill("IterationGroup", $"{JobFieldPrefix}GroupIndex"));
            if (needsGlobalIndexOffset)
                fills.Add(GetFill("IterationOffset", $"{JobFieldPrefix}GlobalIndexOffset"));
            if (needsEntityHandles)
                fills.Add(GetFill("IterationHandles", $"{JobFieldPrefix}EntityHandles"));
            return fills;
        }

        internal static string GetSingleFill(
            string field,
            bool isWrite,
            IEnumerable<string> tagTypes
        ) =>
            GetFill(
                isWrite ? "SingleWrite" : "SingleRead",
                field,
                $"TagSet<{string.Join(", ", tagTypes)}>.Value"
            );

        internal static string GetFill(string method, string field, string tags = "")
        {
            var tagsArg = tags.Length > 0 ? $", {tags}" : "";
            return $"{method}(ref {GenPrefix}job, ref {GenPrefix}job.{field}{tagsArg})";
        }
    }
}
