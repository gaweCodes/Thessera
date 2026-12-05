using GaWeCodes.Thessera.Application.Cqrs;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CryptoShredding;

/// <summary>
/// Finds every stored login and sends <see cref="RemoveOrphanedLogin"/> for each, one login per command.
/// Sign-in removes an orphaned login only when its owner signs in again; this removes the rest, so a
/// login is not kept forever for someone who never returns. A login that fails is tried again at the
/// next run.
/// </summary>
public sealed class OrphanedLoginSweep(string connectionString, IServiceScopeFactory scopes)
{
    private const string LoginStreamPrefix = "login/";

    /// <summary>
    /// Runs one sweep and returns how many logins it removed.
    /// </summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var removed = 0;
        foreach (var login in await ReadLoginsAsync(cancellationToken).ConfigureAwait(false))
        {
            using var scope = scopes.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<ISender>()
                .SendAsync(new RemoveOrphanedLogin(login), cancellationToken)
                .ConfigureAwait(false);
            if (result.IsSuccess && result.Value)
            {
                removed++;
            }
        }

        return removed;
    }

    private async Task<IReadOnlyList<string>> ReadLoginsAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            var command = new NpgsqlCommand("select substr(id, @start) from public.mt_streams where starts_with(id, @prefix)", connection);
            await using (command.ConfigureAwait(false))
            {
                command.Parameters.AddWithValue("start", LoginStreamPrefix.Length + 1);
                command.Parameters.AddWithValue("prefix", LoginStreamPrefix);

                var logins = new List<string>();
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        logins.Add(reader.GetString(0));
                    }
                }

                return logins;
            }
        }
    }
}
