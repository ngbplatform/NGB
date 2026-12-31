using FluentAssertions;
using Moq;
using NGB.Application.Abstractions.Services;
using NGB.Contracts.BusinessObjects;
using NGB.Core.Documents;
using NGB.Metadata.Base;
using NGB.Metadata.Documents.Hybrid;
using NGB.Metadata.Documents.Storage;
using NGB.Persistence.Documents;
using NGB.Persistence.Documents.Universal;
using NGB.Persistence.UnitOfWork;
using NGB.Runtime.BusinessObjects;
using NGB.Runtime.Documents;
using NGB.Runtime.Documents.Derivations;
using NGB.Runtime.Documents.Posting;
using NGB.Runtime.Security;
using NGB.Runtime.Ui;
using NGB.Tools.Exceptions;
using Xunit;

namespace NGB.Runtime.Tests.Documents;

public sealed class DocumentServiceLookupFullCoverageTests
{
    private const string TypeCode = "test.lookup";

    [Fact]
    public async Task Lookup_apis_validate_null_and_return_early_for_limits_empty_inputs_and_blank_type_sets()
    {
        var sut = CreateSut(Mock.Of<IDocumentTypeRegistry>(), Mock.Of<IDocumentReader>());
        var id = Guid.NewGuid();

        Func<Task> nullLookupTypes = async () => await sut.LookupAcrossTypesAsync(
            null!, null, 1, false, default);
        Func<Task> nullReadTypes = async () => await sut.GetByIdsAcrossTypesAsync(
            null!, [id], default);
        Func<Task> nullIds = async () => await sut.GetByIdsAcrossTypesAsync(
            [TypeCode], null!, default);
        await nullLookupTypes.Should().ThrowAsync<NgbArgumentRequiredException>();
        await nullReadTypes.Should().ThrowAsync<NgbArgumentRequiredException>();
        await nullIds.Should().ThrowAsync<NgbArgumentRequiredException>();

        await ((Func<Task>)(() => sut.GetPageAsync(TypeCode, null!, default)))
            .Should().ThrowAsync<NgbArgumentRequiredException>();
        await ((Func<Task>)(() => sut.GetPageAsync(
                TypeCode, new NGB.Contracts.Common.PageRequestDto(Offset: 1, Cursor: " cursor "), default)))
            .Should().ThrowAsync<NgbArgumentInvalidException>();

        (await sut.LookupAcrossTypesAsync([TypeCode], null, 0, false, default)).Should().BeEmpty();
        (await sut.LookupAcrossTypesAsync([], null, 1, false, default)).Should().BeEmpty();
        (await sut.LookupAcrossTypesAsync([" ", "\t"], null, 1, false, default)).Should().BeEmpty();
        (await sut.GetByIdsAcrossTypesAsync([], [id], default)).Should().BeEmpty();
        (await sut.GetByIdsAcrossTypesAsync([TypeCode], [], default)).Should().BeEmpty();
        (await sut.GetByIdsAcrossTypesAsync([" ", "\t"], [id], default)).Should().BeEmpty();
    }

    [Fact]
    public async Task Lookup_apis_reject_excessive_distinct_ids_and_types()
    {
        var metadata = Enumerable.Range(0, NGB.Contracts.Common.PagingLimits.MaxLookupTypes + 1)
            .Select(index => Metadata($"test.lookup.{index}"))
            .ToArray();
        var sut = CreateSut(new DocumentTypeRegistry(metadata), Mock.Of<IDocumentReader>());

        (await sut.GetByIdsAcrossTypesAsync(
            [metadata[0].TypeCode], [Guid.Empty, Guid.Empty], default)).Should().BeEmpty();

        var tooManyIds = Enumerable.Range(0, NGB.Contracts.Common.PagingLimits.MaxLookupIds + 1)
            .Select(_ => Guid.NewGuid())
            .ToArray();
        await ((Func<Task>)(() => sut.GetByIdsAcrossTypesAsync(
                [metadata[0].TypeCode], tooManyIds, default)))
            .Should().ThrowAsync<NgbArgumentOutOfRangeException>();

        await ((Func<Task>)(() => sut.LookupAcrossTypesAsync(
                metadata.Select(static item => item.TypeCode).ToArray(), null, 1, false, default)))
            .Should().ThrowAsync<NgbArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task Lookup_apis_deduplicate_type_codes_delegate_once_and_map_all_rows()
    {
        var meta = new DocumentTypeMetadata(
            TypeCode,
            [
                new DocumentTableMetadata(
                    "doc_test_lookup",
                    TableKind.Head,
                    [
                        new DocumentColumnMetadata("document_id", ColumnType.Guid, Required: true),
                        new DocumentColumnMetadata("display", ColumnType.String, Required: true)
                    ])
            ],
            new DocumentPresentationMetadata("Test lookup"),
            new DocumentMetadataVersion(1, "tests"));
        var registry = new Mock<IDocumentTypeRegistry>(MockBehavior.Strict);
        registry.Setup(x => x.TryGet(TypeCode)).Returns(meta);

        var draftId = Guid.NewGuid();
        var postedId = Guid.NewGuid();
        var rows = new DocumentLookupRow[]
        {
            new(draftId, TypeCode, DocumentStatus.Draft, false, "Draft row", null),
            new(postedId, TypeCode, DocumentStatus.Posted, false, "Posted row", "P-42"),
            new(Guid.NewGuid(), TypeCode, DocumentStatus.MarkedForDeletion, true, null, "D-1")
        };
        IReadOnlyList<DocumentHeadDescriptor>? lookupHeads = null;
        IReadOnlyList<DocumentHeadDescriptor>? readHeads = null;
        var reader = new Mock<IDocumentReader>(MockBehavior.Strict);
        reader.Setup(x => x.LookupAcrossTypesAsync(
                It.IsAny<IReadOnlyList<DocumentHeadDescriptor>>(),
                "needle",
                5,
                true,
                It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<DocumentHeadDescriptor>, string?, int, bool, CancellationToken>(
                (heads, _, _, _, _) => lookupHeads = heads)
            .ReturnsAsync(rows);
        reader.Setup(x => x.GetByIdsAcrossTypesAsync(
                It.IsAny<IReadOnlyList<DocumentHeadDescriptor>>(),
                It.IsAny<IReadOnlyList<Guid>>(),
                It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<DocumentHeadDescriptor>, IReadOnlyList<Guid>, CancellationToken>(
                (heads, _, _) => readHeads = heads)
            .ReturnsAsync(rows);

        var sut = CreateSut(registry.Object, reader.Object);
        var documentTypes = new[] { " ", TypeCode, TypeCode.ToUpperInvariant(), "\t" };

        var lookup = await sut.LookupAcrossTypesAsync(documentTypes, "needle", 5, true, default);
        var byIds = await sut.GetByIdsAcrossTypesAsync(documentTypes, [draftId, postedId], default);

        lookupHeads.Should().ContainSingle(x => x.TypeCode == TypeCode);
        readHeads.Should().ContainSingle(x => x.TypeCode == TypeCode);
        lookup.Should().BeEquivalentTo(byIds, options => options.WithStrictOrdering());
        lookup.Should().HaveCount(3);
        lookup[0].Status.Should().Be(NGB.Contracts.Metadata.DocumentStatus.Draft);
        lookup[1].Status.Should().Be(NGB.Contracts.Metadata.DocumentStatus.Posted);
        lookup[1].Number.Should().Be("P-42");
        lookup[2].Status.Should().Be(NGB.Contracts.Metadata.DocumentStatus.MarkedForDeletion);
        lookup[2].IsMarkedForDeletion.Should().BeTrue();
        lookup[2].Display.Should().BeNull();
        registry.Verify(x => x.TryGet(TypeCode), Times.Exactly(2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Document_references_do_not_disclose_missing_or_mismatched_records(bool forUpdate)
    {
        var id = Guid.NewGuid();
        var repository = new Mock<IDocumentRepository>(MockBehavior.Strict);
        if (forUpdate)
        {
            repository.Setup(x => x.GetForUpdateAsync(id, default)).ReturnsAsync(new DocumentRecord
            {
                Id = id,
                TypeCode = "other",
                DateUtc = DateTime.UnixEpoch,
                Status = DocumentStatus.Posted
            });
        }
        else
        {
            repository.Setup(x => x.GetAsync(id, default)).ReturnsAsync((DocumentRecord?)null);
        }

        var service = CreateSut(new DocumentTypeRegistry([Metadata(TypeCode)]), Mock.Of<IDocumentReader>(), repository.Object);
        var resolver = new BusinessObjectResolver(Mock.Of<ICatalogService>(), service,
            Mock.Of<IGeneralJournalEntryUiService>(), Mock.Of<INgbAccessChecker>());
        var target = new BusinessObjectRef(BusinessObjectKind.Document, TypeCode, id);

        var read = () => resolver.ResolveDocumentAsync(target, forUpdate, default);

        var error = await read.Should().ThrowAsync<BusinessObjectException>();
        error.Which.Kind.Should().Be(NgbErrorKind.NotFound);
    }

    private static DocumentService CreateSut(
        IDocumentTypeRegistry registry,
        IDocumentReader reader,
        IDocumentRepository? repository = null)
        => new(
            Mock.Of<IUnitOfWork>(),
            repository ?? Mock.Of<IDocumentRepository>(),
            Mock.Of<IDocumentDraftService>(),
            registry,
            reader,
            Mock.Of<IDocumentPartsReader>(),
            Mock.Of<IDocumentPartsWriter>(),
            Mock.Of<IDocumentWriter>(),
            Mock.Of<IDocumentPostingService>(),
            Mock.Of<IDocumentDerivationService>(),
            Mock.Of<IDocumentPostingActionResolver>(),
            Mock.Of<IDocumentRelationshipGraphReadService>(),
            NoOpReferencePayloadEnricher.Instance,
            []);

    private static DocumentTypeMetadata Metadata(string typeCode)
        => new(
            typeCode,
            [new DocumentTableMetadata(
                $"doc_{typeCode.Replace(".", "_", StringComparison.Ordinal)}",
                TableKind.Head,
                [
                    new DocumentColumnMetadata("document_id", ColumnType.Guid, Required: true),
                    new DocumentColumnMetadata("display", ColumnType.String, Required: true)
                ])],
            new DocumentPresentationMetadata(typeCode),
            new DocumentMetadataVersion(1, "tests"));
}
