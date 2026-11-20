# Good and bad tests

Test behavior through public interfaces.
Prefer independent expected values and tests that survive internal refactoring.

```csharp
// Good: the expected value comes from a worked example.
Assert.Equal(15m, CalculateTotal([10m, 5m]));

// Bad: the assertion repeats the implementation.
Assert.Equal(items.Sum(), CalculateTotal(items));
```

For persistence, prefer retrieving the created item through the public interface.
Do not inspect internal collaborators or private state when observable behavior is sufficient.
Verify external calls when those calls are themselves part of the behavior.
