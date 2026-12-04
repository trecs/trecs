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
                FromWorldFieldKind.NativeWorldAccessor => "NativeWorld",
                _ => null,
            };

        // ─── Schedule overloads ─────────────────────────────────────────────────

        /// <summary>Of a job that iterates entities.</summary>
        /// <param name="tagParams">Their declarations, each with a comma before it.</param>
        internal static void EmitIterationOverloads(
            StringBuilder sb,
            in JobModel model,
            string ind,
            string tagParams,
            bool hasOwnQuery
        )
        {
            const string scheduleParams =
                ", JobHandle extraDeps = default, int innerloopBatchCount = 0";
            const string schedule = "ScheduleGroups(ref {0}, innerloopBatchCount, extraDeps)";
            const string run = "RunGroups(ref {0})";
            var tags = GetRequestTags(GetTagParams(model));
            if (hasOwnQuery)
            {
                Emit(
                    "JobHandle ScheduleParallel(SystemWorld world",
                    scheduleParams,
                    schedule,
                    "world"
                );
                Emit("void Run(SystemWorld world", "", run, "world");
            }

            var query = $"query{model.AttributeCriteriaChain}";
            Emit("JobHandle ScheduleParallel(SystemQuery query", scheduleParams, schedule, query);
            Emit("void Run(SystemQuery query", "", run, query);

            void Emit(string signature, string moreParams, string call, string target)
            {
                EmitOverload(
                    sb,
                    ind,
                    $"{signature}{tagParams}{moreParams})",
                    earlyOut: null,
                    $"new JobScheduleRequest({target}, {tags}).{string.Format(call, GenPrefix + "job")}"
                );
            }
        }

        /// <summary>Of a job that does not iterate entities.</summary>
        /// <param name="earlyOut">A whole statement.</param>
        /// <param name="call">The method of the request, from its name, with {0} for the job.</param>
        internal static void EmitCustomOverload(
            StringBuilder sb,
            in JobModel model,
            string ind,
            string signature,
            string? earlyOut,
            string call
        ) =>
            EmitOverload(
                sb,
                ind,
                signature,
                earlyOut,
                $"new JobScheduleRequest(world, {GetRequestTags(GetTagParams(model))}).{string.Format(call, GenPrefix + "job")}"
            );

        static void EmitOverload(
            StringBuilder sb,
            string ind,
            string signature,
            string? earlyOut,
            string call
        )
        {
            string body = ind + "    ";
            sb.AppendLine($"{ind}{GeneratedCodeAttributes.Line}");
            sb.AppendLine($"{ind}public {signature}");
            sb.AppendLine($"{ind}{{");
            if (earlyOut != null)
            {
                sb.AppendLine($"{body}{earlyOut}");
            }

            sb.AppendLine($"{body}var {GenPrefix}job = this;");
            var result = signature.Contains("JobHandle Schedule") ? "return " : "";
            sb.AppendLine($"{body}{result}{call};");
            sb.AppendLine($"{ind}}}");
            sb.AppendLine();
        }

        static List<FromWorldFieldEmitModel> GetTagParams(in JobModel model) =>
            model
                .FromWorldFields.Where(f => f.HasScheduleParam)
                // As the overloads declare them: optional ones last.
                .OrderBy(f => f.IsOptionalParam)
                .ToList();

        static string GetRequestTags(List<FromWorldFieldEmitModel> tagParams)
        {
            if (tagParams.Count == 0)
            {
                return "default";
            }

            var tags = tagParams.Select(p =>
                p.IsOptionalParam
                    ? $"{p.ScheduleParamName}.GetValueOrDefault()"
                    : p.ScheduleParamName
            );
            return $"new Unity.Collections.FixedList64Bytes<TagSet> {{ {string.Join(", ", tags)} }}";
        }

        // ─── Fields of the plan ─────────────────────────────────────────────────

        internal static void EmitAddFields(StringBuilder sb, in JobModel model, string ind)
        {
            bool isIteration = model.Kind is JobIterationKind.Aspect or JobIterationKind.Components;
            var tagParams = GetTagParams(model);
            var fills = new List<string>();
            if (isIteration)
            {
                var crit = model.IterationCriteria;
                if (crit.HasTags || crit.MatchByComponents)
                {
                    fills.Add($"Iterate(plan.World.Query(){model.AttributeCriteriaChain})");
                }

                fills.AddRange(
                    GetIterationFills(
                        model.IterationBuffers,
                        model.NeedsGroupField,
                        model.NeedsGlobalIndexOffset,
                        model.NeedsEntityHandleBuffer
                    )
                );
            }

            fills.AddRange(GetWorldFills(model.FromWorldFields, tagParams));
            fills.AddRange(
                model.FromSingleEntityFields.Select(f =>
                    GetSingleFill(f.FieldName, f.IsRef, f.TagTypeDisplays)
                )
            );
            EmitAddFields(sb, ind, fills);
        }

        /// <param name="fills">Calls on the plan builder.</param>
        internal static void EmitAddFields(StringBuilder sb, string ind, IEnumerable<string> fills)
        {
            sb.AppendLine($"{ind}{GeneratedCodeAttributes.Line}");
            sb.AppendLine($"{ind}void IPlannedFields.AddFields(JobPlanBuilder plan)");
            sb.AppendLine($"{ind}{{");
            foreach (var fill in fills)
            {
                sb.AppendLine($"{ind}    plan.{fill};");
            }

            sb.AppendLine($"{ind}}}");
        }

        internal static IEnumerable<string> GetWorldFills(
            IEnumerable<FromWorldFieldEmitModel> fields,
            List<FromWorldFieldEmitModel> tagParams
        ) =>
            fields.Select(f =>
            {
                int parameter = tagParams.FindIndex(p => p.FieldName == f.FieldName);
                var tags =
                    parameter < 0 ? f.InlineTagSetExpression
                    : f.InlineTagSetExpression.Length > 0
                        ? $"plan.Tags({parameter}, {f.InlineTagSetExpression})"
                    : $"plan.Tags({parameter})";
                return GetFill(GetMethod(f.Kind)!, f.FieldName, tags);
            });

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
            return $"{method}(ref this, ref this.{field}{tagsArg})";
        }
    }
}
