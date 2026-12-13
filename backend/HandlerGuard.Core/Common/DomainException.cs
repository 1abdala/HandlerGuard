namespace HandlerGuard.Core.Common;

/// <summary>Base type for errors caused by an operator/API request that violates a domain rule.</summary>
public class DomainException : Exception
{
    public DomainException(string message, string code = "domain_error")
        : base(message)
    {
        Code = code;
    }

    /// <summary>Stable machine-readable error code surfaced to API clients.</summary>
    public string Code { get; }
}

/// <summary>The requested operation is valid in general but not in the current machine/workflow state.</summary>
public class ConflictException : DomainException
{
    public ConflictException(string message, string code = "conflict")
        : base(message, code)
    {
    }
}

/// <summary>The request references something that does not exist.</summary>
public class NotFoundException : DomainException
{
    public NotFoundException(string message, string code = "not_found")
        : base(message, code)
    {
    }
}

/// <summary>The request itself is malformed or violates a safety allowlist.</summary>
public class ValidationException : DomainException
{
    public ValidationException(string message, string code = "validation_failed")
        : base(message, code)
    {
    }
}
