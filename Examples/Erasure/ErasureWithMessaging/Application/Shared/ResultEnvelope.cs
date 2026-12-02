using GaWeCodes.Thessera.Application.Results;

namespace ErasureWithMessaging;

public sealed record ResultEnvelope(bool Success, string Operation, object? Value, IReadOnlyList<FailureView> Failures)
{
    public static ResultEnvelope From<TResult>(string operation, Result<TResult> result)
        where TResult : notnull =>
        result.IsSuccess
            ? new ResultEnvelope(true, operation, result.Value, [])
            : new ResultEnvelope(false, operation, null, [.. result.Failures.Select(FailureView.From)]);

    public static ResultEnvelope From(string operation, Result result) =>
        result.IsSuccess
            ? new ResultEnvelope(true, operation, null, [])
            : new ResultEnvelope(false, operation, null, [.. result.Failures.Select(FailureView.From)]);

    public static ResultEnvelope FromFailure(string operation, string code, string message) =>
        new(false, operation, null, [new FailureView(code, message, FailureCategory.Validation.ToString(), null)]);
}
