using System.Data;
using NGB.Contracts.BusinessObjects;
using NGB.Persistence.BusinessObjects;
using NGB.PostgreSql.Readers;
using NGB.PostgreSql.Tests.TestDoubles;
using Xunit;

namespace NGB.PostgreSql.Tests.Readers;

public sealed class ReferenceUsageQueryTests
{
    [Fact]
    public void CatalogSearchCountsAllGroupsAndSeeksWithinTheRequestedSource()
    {
        var earlier = Source("contact");
        var current = Source("site");
        var after = new BusinessObjectRef(BusinessObjectKind.CatalogItem, current.TypeCode, Guid.NewGuid());

        var query = PostgresReferenceUsageReader.BuildQuery(Guid.NewGuid(), [earlier, current], after, "Depot", 20);

        Assert.NotNull(query);
        var (sql, parameters) = query.Value;
        Assert.Contains("FROM owners0", sql);
        Assert.Contains("id > @AfterId", sql);
        Assert.Contains("lower(@Search)", sql);
        Assert.Contains("h.\"name\"", sql);
        Assert.DoesNotContain("c.number", sql);
        Assert.Equal(after.Id, parameters.Get<Guid>("AfterId"));
    }

    [Fact]
    public async Task ReadWithoutVisibleSourcesReturnsAnEmptyPageWithoutOpeningTheConnection()
    {
        var connection = new RecordingDbConnection();
        var reader = new PostgresReferenceUsageReader(new RecordingUnitOfWork(connection));

        var page = await reader.ReadAsync(Guid.NewGuid(), [], null, null, 20, default);

        Assert.Empty(page.Items);
        Assert.Empty(page.Groups);
        Assert.Equal(0, page.Total);
        Assert.Null(page.NextCursor);
        Assert.Equal(ConnectionState.Closed, connection.State);
        Assert.Empty(connection.Commands);
    }

    private static ReferenceUsageSource Source(string typeCode)
        => new(BusinessObjectKind.CatalogItem, typeCode, typeCode, "catalog_head", "name",
            [new("catalog_head", "parent_id", "Parent", null)], new Dictionary<string, string>());
}
