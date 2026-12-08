namespace GaWeCodes.Thessera.Tests;

[CollectionDefinition(Name)]
public sealed class OpenBaoCollectionDefinition : ICollectionFixture<OpenBaoFixture>, ICollectionFixture<PostgreSqlFixture>
{
    public const string Name = "OpenBao";
}
