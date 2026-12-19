namespace BackgroundCheck.Domain;

/// <summary>A business rule was broken, e.g. an action not allowed in the order's current status.</summary>
public sealed class DomainException(string message) : Exception(message);
