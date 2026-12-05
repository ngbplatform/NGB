using Moq;
using NGB.Application.Abstractions.BusinessObjects;
using NGB.Contracts.BusinessObjects;
using NGB.Definitions;
using NGB.Metadata.Base;
using NGB.Persistence.BusinessObjects;
using NGB.Runtime.BusinessObjects;
using NGB.Runtime.Security;
using NGB.Tools.Exceptions;
using NGB.Tools.Paging;
using Xunit;

namespace NGB.Runtime.Tests.BusinessObjects;

public sealed class ReferenceUsageTests
{
    private static readonly BusinessObjectRef Target = new(BusinessObjectKind.Document, "order", Guid.NewGuid());

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(101, 0, 0)]
    [InlineData(1, 257, 0)]
    [InlineData(100, 256, 4097)]
    public async Task Invalid_query_sizes_are_rejected_before_resolving_an_object(int limit, int searchSize, int cursorSize)
    {
        var service = CreateService();
        await Assert.ThrowsAsync<NgbArgumentInvalidException>(() => service.GetAsync(
            Target, new string('a', searchSize), limit, new string('b', cursorSize), default));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public async Task Inclusive_query_limits_allow_the_reader_to_continue_from_a_valid_cursor(int limit)
    {
        var user = new PermissionSnapshot(null, "admin", true, true, true, 0, []);
        var search = new string('a', 256);
        var scope = OpaqueCursorCodec.BuildKind("where-used", Target.Kind.ToString(), Target.TypeCode,
            Target.Id.ToString("N"), search, user.AccessCacheKey);
        var source = new BusinessObjectRef(BusinessObjectKind.Document, "invoice", Guid.NewGuid());
        var cursor = OpaqueCursorCodec.Encode(scope, source).PadRight(4096);
        var page = new ReferenceUsagePage([], null);
        var reader = new Mock<IReferenceUsageReader>(MockBehavior.Strict);
        reader.Setup(x => x.ReadAsync(Target.Id, It.IsAny<IReadOnlyList<ReferenceUsageSource>>(),
            source, search, limit + 1, default)).ReturnsAsync(page);

        Assert.Same(page, await CreateService(user, reader.Object).GetAsync(Target, search, limit, cursor, default));
        reader.VerifyAll();
    }

    [Theory]
    [InlineData((BusinessObjectKind)99, "order", false)]
    [InlineData(BusinessObjectKind.Document, "order", true)]
    [InlineData(BusinessObjectKind.CatalogItem, " ", false)]
    [InlineData(BusinessObjectKind.Document, null, false)]
    public async Task Requires_a_complete_and_supported_target(BusinessObjectKind kind, string? code, bool emptyId)
    {
        var target = new BusinessObjectRef(kind, code ?? new string('x', 201), emptyId ? Guid.Empty : Guid.NewGuid());
        await Assert.ThrowsAsync<NgbArgumentInvalidException>(() => CreateService().GetAsync(target, null, 1, null, default));
    }

    [Fact]
    public async Task Catalog_target_requires_where_used_permission_before_reading_any_references()
    {
        var target = new BusinessObjectRef(BusinessObjectKind.CatalogItem, "warehouse", Guid.NewGuid());
        var access = new Mock<INgbAccessChecker>(MockBehavior.Strict);
        access.Setup(x => x.RequireAsync("catalog", "warehouse", "view_where_used", default))
            .ThrowsAsync(new UnauthorizedAccessException());
        var service = new ReferenceUsageService(
            new Mock<IBusinessObjectResolver>(MockBehavior.Strict).Object, access.Object,
            new(Definitions().Build()), new Mock<IReferenceUsageReader>(MockBehavior.Strict).Object);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetAsync(target, null, 25, null, default));
        access.VerifyAll();
    }

    [Theory]
    [InlineData(BusinessObjectKind.Document, "invoice", true)]
    [InlineData(BusinessObjectKind.Document, "unknown", false)]
    [InlineData(BusinessObjectKind.CatalogItem, "invoice", false)]
    public async Task Rejects_a_cursor_that_does_not_identify_an_authorized_source(
        BusinessObjectKind kind, string source, bool emptyId)
    {
        var user = new PermissionSnapshot(null, "admin", true, true, true, 0, []);
        var scope = OpaqueCursorCodec.BuildKind("where-used", Target.Kind.ToString(), Target.TypeCode,
            Target.Id.ToString("N"), null, user.AccessCacheKey);
        var cursor = OpaqueCursorCodec.Encode(scope, new BusinessObjectRef(kind, source, emptyId ? Guid.Empty : Guid.NewGuid()));

        await Assert.ThrowsAsync<NgbArgumentInvalidException>(() => CreateService(user).GetAsync(Target, "  ", 25, cursor, default));
    }

    [Fact]
    public void Index_preserves_independent_links_and_only_indexes_supported_object_references()
    {
        var definitions = Definitions();
        definitions.AddDocumentRelationshipType("related", relationship => relationship.Name("Related record").ManyToMany());
        definitions.AddDocumentRelationshipType("fulfills", relationship => relationship.Name("Fulfills")
            .ManyToMany().AllowFromDocumentTypes("invoice").AllowToDocumentTypes("order"));
        var index = new ReferenceUsageIndex(definitions.Build());
        var incoming = index.Get(Target);
        var invoice = Assert.Single(incoming, item => item.TypeCode == "invoice");

        Assert.Equal("invoice", invoice.Label);
        Assert.Null(invoice.DisplayColumn);
        var field = Assert.Single(invoice.Fields);
        Assert.Equal("source order", field.Label);
        Assert.Equal("copied_from", field.MirroredRelationship);
        Assert.Equal("Related record", invoice.Relationships["related"]);
        Assert.Equal("Fulfills", invoice.Relationships["fulfills"]);
        var order = Assert.Single(incoming, item => item.TypeCode == "order");
        Assert.Empty(order.Fields);
        Assert.DoesNotContain("fulfills", order.Relationships.Keys);
        var invoiceTarget = new BusinessObjectRef(BusinessObjectKind.Document, "invoice", Target.Id);
        Assert.All(index.Get(invoiceTarget), source => Assert.DoesNotContain("fulfills", source.Relationships.Keys));
        Assert.Empty(index.Get(new(BusinessObjectKind.CatalogItem, "order", Target.Id)));
    }

    private static ReferenceUsageService CreateService(PermissionSnapshot? snapshot = null, IReferenceUsageReader? reader = null)
    {
        var resolver = new Mock<IBusinessObjectResolver>(MockBehavior.Strict);
        var access = new Mock<INgbAccessChecker>(MockBehavior.Strict);
        if (snapshot is not null)
        {
            resolver.Setup(x => x.ResolveAsync(Target, default)).ReturnsAsync(new ResolvedBusinessObject(Target, "Order"));
            access.Setup(x => x.RequireAsync("document", Target.TypeCode, "view_where_used", default)).Returns(Task.CompletedTask);
            access.Setup(x => x.GetSnapshotAsync(default)).ReturnsAsync(snapshot);
        }

        return new(resolver.Object, access.Object, new(Definitions().Build()),
            reader ?? new Mock<IReferenceUsageReader>(MockBehavior.Strict).Object);
    }

    private static DefinitionsBuilder Definitions()
    {
        var builder = new DefinitionsBuilder();
        builder.AddDocument("order", doc => doc.Metadata(new("order", [new("test_order", TableKind.Head, [])])));
        builder.AddDocument("invoice", doc => doc.Metadata(new("invoice", [
            new("test_invoice", TableKind.Head, [
                new("source_order", ColumnType.Guid)
                {
                    ReferenceTarget = new DocumentLookupSourceMetadata(["order"]),
                    EquivalentRelationshipCode = "copied_from"
                },
                new("account", ColumnType.Guid, Lookup: new ChartOfAccountsLookupSourceMetadata())
            ])
        ])));
        return builder;
    }
}
