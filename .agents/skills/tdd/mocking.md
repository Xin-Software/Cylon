# When to mock

Prefer real internal collaborators.
Use suitable test databases when practical.
Substitute external services, time, randomness, or file access where isolation needs them.
Check the observable behavior, not incidental call order.

Inject an external dependency rather than constructing it inside the operation:

```csharp
public interface IPaymentGateway
{
    Receipt Charge(decimal total);
}

public sealed class Checkout(IPaymentGateway gateway)
{
    public Receipt Pay(decimal total) => gateway.Charge(total);
}
```

Give each external operation a specific contract.
Avoid a generic request method that forces tests to branch on endpoint strings.
