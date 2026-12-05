using NGB.Contracts.BusinessObjects;
using NGB.Persistence.BusinessObjects;
using NGB.PostgreSql.Readers;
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
        Assert.Null(PostgresReferenceUsageReader.BuildQuery(Guid.NewGuid(), [], after, null, 20));
    }

    private static ReferenceUsageSource Source(string typeCode)
        => new(BusinessObjectKind.CatalogItem, typeCode, typeCode, "catalog_head", "name",
            [new("catalog_head", "parent_id", "Parent", null)], new Dictionary<string, string>());
}
