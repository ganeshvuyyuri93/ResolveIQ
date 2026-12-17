namespace ResolveIQ.Application;

public sealed class ValidationException(IReadOnlyList<string> errors) : Exception(string.Join(" ", errors))
{
    public IReadOnlyList<string> Errors { get; } = errors;
    public ValidationException(string error) : this([error]) { }
}

public sealed class NotFoundException(string message) : Exception(message);

public sealed class FeatureDisabledException(string message) : Exception(message);
