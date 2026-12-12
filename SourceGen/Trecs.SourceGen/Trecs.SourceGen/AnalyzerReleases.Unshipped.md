; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
TRECS085 | Trecs | Error | [FromWorld] field sets MatchByComponents, but has tags or is not a lookup
TRECS132 | Trecs | Error | [OnAdded] or [OnRemoved] method has no [ForEachEntity], cannot register on its own, or has a query or parameter that only a job supports
TRECS133 | Trecs | Error | A system that is a struct has something that only a class supports
TRECS134 | Trecs | Error | [BurstCompile] on a method of a system, or [RunInBurst] on a method it cannot apply to
TRECS135 | Trecs | Error | A world event attribute, such as [OnSubmissionCompleted], on a method that cannot be a hook

### Removed Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
TRECS072 | Trecs | Error | IJobParallelForDefer is not supported on a [ForEachEntity] job
TRECS121 | Trecs | Error | [Input] component must not contain persistent-pointer fields — replaced by runtime InputHandleValidator<T>
