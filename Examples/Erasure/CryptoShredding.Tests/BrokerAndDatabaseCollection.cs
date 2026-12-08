using GaWeCodes.Thessera.Tests;

[CollectionDefinition(Name)]
public sealed class BrokerAndDatabaseCollection
    : ICollectionFixture<PostgreSqlFixture>, ICollectionFixture<RabbitMqFixture>, ICollectionFixture<OpenBaoFixture>
{
    public const string Name = "BrokerAndDatabase";
}
