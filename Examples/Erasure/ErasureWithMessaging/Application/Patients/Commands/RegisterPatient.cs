using GaWeCodes.Thessera.Application.Cqrs;

namespace ErasureWithMessaging;

public sealed record RegisterPatient(string Name) : ICommand<OperationResponse>;
