namespace CryptoShredding;

public sealed record OperationResponse(string Operation, Guid Id);

public sealed record PatientView(Guid Id, string Name, DateOnly BirthDate, decimal? Kilograms, IReadOnlyList<string> Logins);
