using System.Data;
using FluentAssertions;
using Moq;
using NGB.Contracts.BusinessObjects;
using NGB.Persistence.Communications;
using NGB.Persistence.Outbox;
using NGB.Persistence.Security;
using NGB.PostgreSql.Attachments;
using NGB.PostgreSql.Communications;
using NGB.PostgreSql.Tests.TestDoubles;
using NGB.Tools.Exceptions;
using Xunit;

namespace NGB.PostgreSql.Tests.Communications;

public sealed class CommunicationRepositoryTests
{
    private const string Consumer = "communications.email";
    private static readonly DateTime Now = DateTime.UnixEpoch.AddDays(1);

    [Theory]
    [InlineData(true, null, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public async Task Lock_requires_the_same_active_user(bool active, bool? same, bool expected)
    {
        var user = Guid.NewGuid();
        using var rows = new DataTable();
        rows.Columns.Add("UserId", typeof(Guid));
        rows.Columns.Add("IsActive", typeof(bool));
        rows.Columns.Add("AccessVersion", typeof(long));
        rows.Rows.Add(user, active, 3L);
        var connection = new RecordingDbConnection(_ => rows.CreateDataReader());
        var versions = new Mock<IUserAccessVersionRepository>(MockBehavior.Strict);
        var repository = new PostgresCommunicationRepository(new RecordingUnitOfWork(connection, true), versions.Object);

        Guid? identity = same switch
        {
            true => user,
            false => Guid.NewGuid(),
            null => null
        };
        var locked = await repository.LockActorAsync("subject", identity, 3, default);

        locked.Should().Be(expected);
        versions.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task An_empty_attachment_selection_needs_no_database_roundtrip()
    {
        var connection = new RecordingDbConnection();
        var repository = new PostgresAttachmentRepository(new RecordingUnitOfWork(connection));
        var target = new BusinessObjectRef(BusinessObjectKind.Document, "example.order", Guid.NewGuid());

        var files = await repository.GetByIdsAsync(target, [], false, default);

        files.Should().BeEmpty();
        connection.Commands.Should().BeEmpty();
    }

    [Fact]
    public async Task An_expired_workbook_reservation_cannot_be_marked_ready()
    {
        var connection = new RecordingDbConnection(nonQuery: _ => 0);
        var repository = new PostgresCommunicationHistoryRepository(new RecordingUnitOfWork(connection, true));

        var mark = () => repository.MarkReadyAsync(Guid.NewGuid(), Now, default);

        await mark.Should().ThrowAsync<NgbInvariantViolationException>().WithMessage("*reservation expired*");
    }

    [Fact]
    public async Task A_partial_outbox_batch_fails_the_operation()
    {
        var connection = new RecordingDbConnection(nonQuery: _ => 1);
        var repository = new PostgresCommunicationRepository(new RecordingUnitOfWork(connection, true),
            Mock.Of<IUserAccessVersionRepository>());
        var operation = new CommunicationOperation(Guid.NewGuid(), "actor", null, CommunicationSource.PlatformJob,
            "job", "request", "fingerprint", null, null, null, Guid.NewGuid(), null, Now);
        var delivery = new DeliveryRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "first", "provider",
            RecipientKind.System, null, "user", null, "first@example.test", null);
        var other = delivery with { Id = Guid.NewGuid(), EventId = Guid.NewGuid(), DeduplicationKey = "second" };

        var append = () => repository.AppendBatchAsync(operation, Consumer, [delivery, other], null, default);

        await append.Should().ThrowAsync<NgbInvariantViolationException>().WithMessage("*matching delivery*");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Completion_respects_claim_time_and_requires_ownership(int updated)
    {
        using var rows = new DataTable();
        rows.Columns.Add("Started", typeof(DateTime));
        rows.Rows.Add(Now);
        var connection = new RecordingDbConnection(_ => rows.CreateDataReader(), _ => updated);
        var outbox = new Mock<IOutboxEventRepository>();
        var repository = new PostgresDeliveryRepository(new RecordingUnitOfWork(connection, true), outbox.Object);
        var claim = new DeliveryClaim
        {
            Id = Guid.NewGuid(),
            EventId = Guid.NewGuid(),
            ClaimNumber = 2,
            SenderKey = "sender@example.test",
            Address = "user@example.test",
            Subject = "Subject",
            BodyText = "Body"
        };
        var result = new DeliveryResult(DeliveryStatus.Accepted, "accepted", null, true, false);

        var finish = () => repository.FinishAsync(claim, Consumer, result, Now.AddSeconds(-1), default);

        if (updated == 0)
        {
            await finish.Should().ThrowAsync<NgbInvariantViolationException>().WithMessage("*ownership changed*");
            outbox.VerifyNoOtherCalls();
        }
        else
        {
            (await finish()).Should().BeTrue();
            outbox.Verify(x => x.MarkCompletedAsync(claim.EventId, Consumer, claim.ClaimNumber, Now, default), Times.Once);
        }
    }
}
