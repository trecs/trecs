# Aspect Interfaces

An aspect interface lets a helper method work across several aspects that expose the same component properties, with a different concrete struct at each call site.

An aspect interface is a `partial interface` that extends `IAspect` and lists `IRead<>` / `IWrite<>` like a concrete aspect. The source generator emits `ref readonly` / `ref` property declarations for those components (and `IAspect` provides `EntityIndex`):

```csharp
// Assumes [Unwrap] Position and Velocity wrapping float3
public partial interface IBoid : IAspect, IWrite<Position>, IRead<Velocity> { }

// Two aspects satisfying the contract, each adding its own components.
partial struct MovementAspect : IBoid, IWrite<Acceleration> { }
partial struct WrapAspect     : IBoid { }

// Generic helper — no boxing, no virtual dispatch.
public static class BoidIntegration
{
    public static void StepAndWrap<T>(in T boid, float halfSize, float dt) where T : IBoid
    {
        ref var p = ref boid.Position;
        p += boid.Velocity * dt;
        if (p.x >  halfSize) p.x -= halfSize * 2;
        if (p.x < -halfSize) p.x += halfSize * 2;
        if (p.z >  halfSize) p.z -= halfSize * 2;
        if (p.z < -halfSize) p.z += halfSize * 2;
    }
}
```

Rules:

- The interface must be `partial` (`TRECS020`) and inherit from `IAspect` (either directly or through another aspect interface).
- Aspect interfaces compose: one can extend another, and all `IRead<>` / `IWrite<>` components merge into the concrete aspect (duplicate component declarations across merged interfaces trigger `TRECS016`).
- Iteration entry points (`[ForEachEntity]`, `[FromSingleEntity]`) still require a concrete aspect struct. Aspect interfaces are for polymorphic helpers called *from* iteration, not the iteration parameter itself.

See [Sample 13 — Aspect Interfaces](../samples/13-aspect-interfaces.md) for a complete example.
