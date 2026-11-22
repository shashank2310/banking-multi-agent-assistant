namespace Banking_Multi_Agent_Assistant.Services;

public sealed class DependencyNotConfiguredException(string dependency)
    : Exception($"The required service '{dependency}' is not configured.")
{
    public string Dependency { get; } = dependency;
}
