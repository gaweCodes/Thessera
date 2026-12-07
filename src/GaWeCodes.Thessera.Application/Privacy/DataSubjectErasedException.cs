namespace GaWeCodes.Thessera.Application.Privacy;

/// <summary>
/// Thrown when personal data is written for a data subject that was erased and still has a tombstone.
/// </summary>
/// <remarks>
/// Writing it would be shredded again at the next start, when the erasure is re-applied. It surfaces
/// only for state restored from a backup taken before the erasure, or for a message still in flight
/// when the subject was erased. The dispatcher turns it into a failure with <see cref="FailureCode"/>
/// in the <c>NotFound</c> category, and a policy does not retry such a command.
/// </remarks>
public sealed class DataSubjectErasedException : InvalidOperationException
{
    /// <summary>
    /// The code of the failure a command ends with when it hits this exception.
    /// </summary>
    public const string FailureCode = "gdpr.data_subject_erased";

    /// <summary>
    /// Initializes a new instance with a generic message.
    /// </summary>
    public DataSubjectErasedException()
        : base("The data subject was erased, so its personal data cannot be written again.")
    {
    }

    /// <summary>
    /// Initializes a new instance with a message.
    /// </summary>
    /// <param name="message">The explanation, naming the subject.</param>
    public DataSubjectErasedException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Initializes a new instance with a message and its cause.
    /// </summary>
    /// <param name="message">The explanation, naming the subject.</param>
    /// <param name="innerException">The underlying cause.</param>
    public DataSubjectErasedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
