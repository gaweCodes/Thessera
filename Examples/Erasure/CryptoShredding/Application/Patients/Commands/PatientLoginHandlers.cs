using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Results;

namespace CryptoShredding;

/// <summary>
/// Sent only by <see cref="ListLoginOnPatientPolicy"/>, which may run more than once: a login already
/// listed, or a patient that no longer exists, counts as success.
/// </summary>
public sealed class AddPatientLoginHandler(IRepository<Patient, PatientId> repository) : ICommandHandler<AddPatientLogin>
{
    public async Task<Result> HandleAsync(AddPatientLogin command, CancellationToken cancellationToken)
    {
        var patient = await repository.GetByIdAsync(new PatientId(command.PatientId), cancellationToken).ConfigureAwait(false);
        patient?.AddLogin(new LoginKey(command.Login));
        return Result.Success();
    }
}

/// <summary>
/// Sent only by <see cref="UnlistLoginOnPatientPolicy"/>, which may run more than once: a login no
/// longer listed, or a patient that no longer exists, counts as success.
/// </summary>
public sealed class RemovePatientLoginHandler(IRepository<Patient, PatientId> repository) : ICommandHandler<RemovePatientLogin>
{
    public async Task<Result> HandleAsync(RemovePatientLogin command, CancellationToken cancellationToken)
    {
        var patient = await repository.GetByIdAsync(new PatientId(command.PatientId), cancellationToken).ConfigureAwait(false);
        patient?.RemoveLogin(new LoginKey(command.Login));
        return Result.Success();
    }
}
