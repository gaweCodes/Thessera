namespace CryptoShredding;

public sealed record OperationResponse(string Operation, Guid Id);

/// <summary>
/// The patient a login belongs to. <see langword="null"/> when the login pointed to an erased patient:
/// it was removed in the same step, and the identity has to be linked again.
/// </summary>
public sealed record SignInResponse(Guid? PatientId);

public sealed record PatientView(Guid Id, string Name, DateOnly BirthDate, decimal? Kilograms, IReadOnlyList<string> Logins);
