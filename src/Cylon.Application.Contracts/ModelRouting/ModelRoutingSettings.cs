namespace Cylon.Application.Contracts.ModelRouting;

public sealed record ModelRoutingSettings(
    string? Low,
    string? Medium,
    string? High,
    string? VeryHigh,
    bool StrictModelEnforcement);
