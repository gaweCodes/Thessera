using GaWeCodes.Thessera.Application.Cqrs;

namespace GaWeCodes.Thessera.Gdpr.Erasure;

internal sealed class ErasureCommandFactory(Func<string, ICommand> create)
{
    public ICommand Create(string subjectId) =>
        create(subjectId) ?? throw new InvalidOperationException(
            $"The erase command factory returned no command for the data subject '{subjectId}'. It has to return the " +
            "command that removes the subject's aggregates.");
}
