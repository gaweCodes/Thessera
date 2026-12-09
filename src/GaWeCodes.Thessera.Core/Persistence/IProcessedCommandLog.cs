namespace GaWeCodes.Thessera.Core.Persistence;

/// <summary>
/// Remembers which commands a store has committed, so a command delivered again is skipped instead
/// of run twice.
/// </summary>
/// <remarks>
/// A store registers this next to its unit of work, under the same key. A mark is written by the
/// store's next commit, in the same transaction as the command's own changes: it exists exactly when
/// they do.
/// </remarks>
public interface IProcessedCommandLog
{
    /// <summary>
    /// Determines whether a command with this identity has been committed.
    /// </summary>
    /// <param name="commandId">The command's identity.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns><see langword="true"/> if its mark has been committed.</returns>
    Task<bool> ContainsAsync(Guid commandId, CancellationToken cancellationToken);

    /// <summary>
    /// Stages the mark for a command, to be written by the store's next commit.
    /// </summary>
    /// <param name="commandId">The command's identity.</param>
    /// <param name="processedAt">When it was processed; <see cref="PurgeAsync"/> compares against it.</param>
    void Record(Guid commandId, DateTimeOffset processedAt);

    /// <summary>
    /// Moves a committed mark's processing time forward, so a command still being retried keeps its
    /// mark for a full retention period from its latest attempt.
    /// </summary>
    /// <param name="commandId">The command's identity.</param>
    /// <param name="processedAt">The latest attempt; <see cref="PurgeAsync"/> compares against it.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes once the mark is updated.</returns>
    /// <remarks>Writes at once, not with the store's next commit: a skipped command has none.</remarks>
    Task RefreshAsync(Guid commandId, DateTimeOffset processedAt, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the marks processed before a point in time.
    /// </summary>
    /// <param name="processedBefore">Marks older than this are deleted.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes once the marks are deleted.</returns>
    Task PurgeAsync(DateTimeOffset processedBefore, CancellationToken cancellationToken);
}
