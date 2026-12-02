using GaWeCodes.Thessera.Application.Cqrs;

namespace Erasure;

public sealed record RegisterPatient(string Name) : ICommand<OperationResponse>;
