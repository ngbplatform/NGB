using FluentAssertions;
using Moq;
using NGB.Communications.Delivery;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Communications;
using NGB.Persistence.Communications;
using Xunit;

namespace NGB.Runtime.Tests.Communications;

public sealed class DeliveryHistoryQueryTests
{
    private static readonly HistoryScope Scope = new("actor", null, true, false, false, [], []);

    [Fact]
    public void Direction_and_seek_position_do_not_disable_the_unfiltered_feed()
    {
        var page = new DeliveryHistoryQuery(Scope, Ascending: true, AfterUtc: DateTime.UtcNow, AfterId: Guid.NewGuid());
        page.HasFilters.Should().BeFalse();
        DeliveryHistoryQuery[] selective =
        [
            page with { DeliveryId = Guid.NewGuid() },
            page with { Target = new BusinessObjectRef(BusinessObjectKind.Document, "order", Guid.NewGuid()) },
            page with { FromUtc = DateTime.UtcNow },
            page with { UntilUtc = DateTime.UtcNow },
            page with { Channel = NotificationDeliveryChannel.Email },
            page with { Source = CommunicationSource.WorkCenter },
            page with { Status = DeliveryStatus.Accepted },
            page with { Search = "order" },
            page with { Sender = "sender" },
            page with { TypeCode = "order" },
            page with { Template = "notice" },
            page with { Provider = "fixture" },
            page with { HasFiles = false }
        ];

        selective.Should().OnlyContain(query => query.HasFilters);
    }

    [Fact]
    public async Task Existing_repository_implementations_receive_the_same_scope_filters_and_position()
    {
        var repository = new Mock<ICommunicationHistoryRepository>(MockBehavior.Strict);
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var now = DateTime.UtcNow;
        var query = new DeliveryHistoryQuery(Scope, Guid.NewGuid(),
            new BusinessObjectRef(BusinessObjectKind.Document, "order", Guid.NewGuid()), true, now, Guid.NewGuid(),
            now.AddDays(-1), now.AddDays(1), NotificationDeliveryChannel.Push, CommunicationSource.WorkCenter,
            DeliveryStatus.Failed, "search", "sender", "order", "notice", "fixture", false);
        HistoryQuery? received = null;
        repository.Setup(x => x.ReadAsync(query, token)).CallBase();
        repository.Setup(x => x.SearchAsync(It.IsAny<HistoryQuery>(), token))
            .Callback<HistoryQuery, CancellationToken>((legacy, _) => received = legacy)
            .ReturnsAsync(Array.Empty<HistoryRecord>());

        await repository.Object.ReadAsync(query, token);

        received.Should().NotBeNull();
        received!.ToQuery().Should().Be(query);
        received.Filters.Channel.Should().Be("Push");
        received.Filters.Source.Should().Be("WorkCenter");
        received.Filters.Status.Should().Be("Failed");
    }

    [Fact]
    public async Task Existing_repositories_check_visibility_with_the_same_scope_and_object_filter()
    {
        var repository = new Mock<ICommunicationHistoryRepository>(MockBehavior.Strict);
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var target = new BusinessObjectRef(BusinessObjectKind.CatalogItem, "partner", Guid.NewGuid());
        var query = new DeliveryHistoryQuery(Scope, Target: target);
        repository.Setup(x => x.HasVisibleHistoryAsync(Scope, target, token)).CallBase();
        repository.Setup(x => x.ReadAsync(query, token)).CallBase();
        repository.Setup(x => x.SearchAsync(It.Is<HistoryQuery>(q => q.ToQuery() == query), token))
            .ReturnsAsync(Array.Empty<HistoryRecord>());

        (await repository.Object.HasVisibleHistoryAsync(Scope, target, token)).Should().BeFalse();
        repository.VerifyAll();
    }

    [Fact]
    public async Task Existing_repositories_find_visible_types_across_pages_with_the_same_scope()
    {
        var repository = new Mock<ICommunicationHistoryRepository>(MockBehavior.Strict);
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        string[] codes = ["order"];
        var first = new DeliveryHistoryQuery(Scope, TypeCode: codes[0]);
        var page = Enumerable.Range(0, CommunicationRequestLimits.HistoryPageSize + 1)
            .Select(i => Row(i, BusinessObjectKind.Document))
            .ToArray();
        var next = first with { AfterUtc = page[^1].CreatedAtUtc, AfterId = page[^1].Id };

        repository.Setup(x => x.VisibleHistoryTypesAsync(Scope, codes, token)).CallBase();
        repository.Setup(x => x.ReadAsync(first, token)).ReturnsAsync(page);
        repository.Setup(x => x.ReadAsync(next, token)).ReturnsAsync([Row(page.Length, BusinessObjectKind.CatalogItem)]);

        var types = await repository.Object.VisibleHistoryTypesAsync(Scope, codes, token);

        types.Should().BeEquivalentTo(new[]
        {
            new HistoryRecordType(BusinessObjectKind.Document, codes[0]),
            new HistoryRecordType(BusinessObjectKind.CatalogItem, codes[0])
        });
        repository.VerifyAll();

        HistoryRecord Row(int index, BusinessObjectKind kind) => new()
        {
            Id = Guid.NewGuid(),
            CreatedAtUtc = DateTime.UnixEpoch.AddMinutes(-index),
            ObjectId = Guid.NewGuid(),
            ObjectKind = (short)kind,
            TypeCode = codes[0],
            Address = "",
            Subject = "",
            Sender = "",
            Definition = "",
            Template = "",
            TemplateVersion = "",
            Provider = ""
        };
    }

    [Fact]
    public void Legacy_repository_uses_the_parsed_filters_and_seek_values()
    {
        var filters = new HistorySearchDto(Cursor: "opaque", Ascending: true, Channel: "Email", Status: "Failed",
            Source: "PlatformJob", Search: "item", Sender: "sender", TypeCode: "order", Template: "notice",
            Provider: "test", HasFiles: false);
        var query = new HistoryQuery(Scope, filters, (short)NotificationDeliveryChannel.Sms,
            (short)CommunicationSource.WorkCenter, (short)DeliveryStatus.Accepted, DateTime.UtcNow, Guid.NewGuid());

        query.ToQuery().Should().Be(new DeliveryHistoryQuery(Scope, Ascending: true,
            AfterUtc: query.AfterUtc, AfterId: query.AfterId, Channel: NotificationDeliveryChannel.Sms,
            Source: CommunicationSource.WorkCenter, Status: DeliveryStatus.Accepted, Search: "item", Sender: "sender",
            TypeCode: "order", Template: "notice", Provider: "test", HasFiles: false));
    }
}
