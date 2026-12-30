using FluentAssertions;
using Moq;
using NGB.Persistence.Communications;
using NGB.Persistence.UnitOfWork;
using NGB.Runtime.Communications;
using NGB.Tools.Exceptions;
using Xunit;

namespace NGB.Runtime.Tests.Communications;

public sealed class NotificationQueueTests
{
    [Fact]
    public async Task Missing_request_is_rejected_before_opening_a_transaction()
    {
        var uow = new Mock<IUnitOfWork>(MockBehavior.Strict);
        var queue = new NotificationQueue(new CommunicationQueue(
            uow.Object,
            Mock.Of<ICommunicationRepository>(),
            Mock.Of<ICommunicationOutbox>(),
            new CommunicationProviders([]),
            TimeProvider.System));

        var enqueue = () => queue.EnqueueAsync(null!, default);

        var error = await enqueue.Should().ThrowAsync<NgbArgumentRequiredException>();
        error.Which.ParamName.Should().Be("request");
        uow.VerifyNoOtherCalls();
    }
}
