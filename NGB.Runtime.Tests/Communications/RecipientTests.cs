using FluentAssertions;
using NGB.Communications.Delivery;
using NGB.Communications.Destinations;
using NGB.Communications.Providers;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Communications;
using NGB.Definitions.Communications;
using NGB.Runtime.Communications;
using NGB.Runtime.Security;
using NGB.Tools.Exceptions;
using Xunit;

namespace NGB.Runtime.Tests.Communications;

public sealed class RecipientTests
{
    private static readonly BusinessRecipient Tenant = new(Guid.NewGuid(), "Tenant", "tenant@example.test");
    private static readonly RecipientEditDto Related = new(Tenant.Id, "Other", "untrusted@example.test", "Balance", "Hello");
    private static readonly RecipientEditDto Manual = new(null, " Helper ", " helper@example.test ", "Balance", "Hello");
    private static readonly PrepareCommunicationDto Scenario = new(
        new BusinessObjectRef(BusinessObjectKind.Document, "sample.order", Guid.NewGuid()),
        "case.abc", new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31));

    [Fact]
    public void Resolves_the_current_contact_and_only_deduplicates_identical_content()
    {
        var context = Context();
        var request = Request(Related, Related, Manual, Manual);
        var result = CommunicationPreparation.Recipients(request, context);

        result.Should().HaveCount(2);
        result[0].Address.Should().Be(Tenant.Address);
        result[0].Name.Should().Be(Tenant.Name);
        result[1].Address.Should().Be("helper@example.test");
        result[1].Name.Should().Be("Helper");

        var different = () => CommunicationPreparation.Recipients(Request(Related, Related with { Message = "Changed" }), context);
        different.Should().Throw<NgbArgumentInvalidException>();
        var shared = () => CommunicationPreparation.Recipients(Request(Related, Manual with { Address = "TENANT@example.test" }), context);
        shared.Should().Throw<NgbArgumentInvalidException>();
    }

    [Fact]
    public void Mailbox_and_display_name_have_independent_bounds()
    {
        var label = new string('a', 63);
        var mailbox = $"{label}@{label}.{label}.{new string('b', 62)}";
        mailbox.Length.Should().Be(254);

        CommunicationAddress.IsMailbox(mailbox).Should().BeTrue();
        CommunicationAddress.IsMailbox(mailbox + "b").Should().BeFalse();
        CommunicationAddress.IsDisplayName(new string('A', 256)).Should().BeTrue();
        CommunicationAddress.IsDisplayName(new string('A', 257)).Should().BeFalse();
    }

    [Theory]
    [InlineData("+123456", false)]
    [InlineData("+1234567", true)]
    [InlineData("+123456789012345", true)]
    [InlineData("+1234567890123456", false)]
    [InlineData("+123456٧", false)]
    [InlineData("12345678", false)]
    public void Sms_number_requires_a_prefix_and_ascii_digits(string address, bool valid)
    {
        CommunicationAddress.IsSmsNumber(address).Should().Be(valid);
    }

    [Fact]
    public void Revoked_manual_access_and_missing_related_contacts_are_not_interchangeable()
    {
        var context = Context() with { Manual = false };
        var prepared = CommunicationPreparation.Prepare(Scenario, context);
        prepared.Manual.Should().BeNull();
        prepared.Recipients.Should().ContainSingle().Which.Valid.Should().BeTrue();

        var custom = () => CommunicationPreparation.Recipients(Request(Manual), context);
        custom.Should().Throw<NgbPermissionDeniedException>();
        var missing = () => CommunicationPreparation.Recipients(Request(Related with { RecipientId = Guid.NewGuid() }), context);
        missing.Should().Throw<CommunicationConflictException>();
        var stale = () => CommunicationPreparation.Recipients(Request(Related) with { Version = "old" }, context);
        stale.Should().Throw<CommunicationConflictException>();
    }

    [Fact]
    public void Content_limits_are_in_utf8_bytes_and_no_invalid_edit_is_silently_dropped()
    {
        var context = Context();
        var full = Manual with { Subject = new string('Є', 499), Message = new string('Є', 32768) };

        CommunicationPreparation.Recipients(Request(full), context).Should().ContainSingle()
            .Which.Message.Should().Be(full.Message);

        foreach (var invalid in new[]
        {
            full with { Subject = full.Subject + "!" },
            full with { Message = full.Message + "!" },
            Manual with { Name = new string('x', 257) },
            Manual with { Name = "Name\nInjected" },
            Manual with { Subject = "Hello\r\nBcc: hidden@example.test" },
            Manual with { Subject = "  " },
            Manual with { Message = "  " },
            Manual with { Message = "body\0hidden" },
            Manual with { Address = null },
            Manual with { Address = "first@example.test,second@example.test" }
        })
        {
            var preview = () => CommunicationPreparation.Recipients(Request(Related, invalid), context);
            preview.Should().Throw<NgbArgumentInvalidException>();
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void Recipient_count_is_checked_before_deduplication(int count)
    {
        var context = Context();
        var request = Request(Enumerable.Repeat(Manual, count).ToArray());

        var preview = () => CommunicationPreparation.Recipients(request, context);

        preview.Should().Throw<NgbArgumentInvalidException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("12345678")]
    [InlineData("+123456")]
    [InlineData("+1234567891234567")]
    [InlineData("+123456٧")]
    [InlineData("+123 4567")]
    public void Sms_rejects_missing_or_noncanonical_international_numbers(string? address)
    {
        var context = Context(sms: true);
        var edit = Manual with { Address = address, Subject = "" };

        var preview = () => CommunicationPreparation.Recipients(Request(edit), context);

        preview.Should().Throw<NgbArgumentInvalidException>();
    }

    [Theory]
    [InlineData("+1234567")]
    [InlineData("+123456789123456")]
    public void Sms_accepts_boundary_numbers_and_has_no_html_or_required_subject(string address)
    {
        var context = Context(sms: true);
        var prepared = CommunicationPreparation.Prepare(Scenario, context);
        prepared.Manual!.Valid.Should().BeFalse();
        prepared.Recipients.Single().Valid.Should().BeFalse();

        var edit = Manual with { Address = address, Subject = "", Name = null };
        var result = CommunicationPreparation.Recipients(Request(edit), context);

        result.Should().ContainSingle().Which.Should().Be(new PreviewRecipientDto(null, null, address, "", "Hello", null));
    }

    private static PreviewCommunicationDto Request(params RecipientEditDto[] recipients)
        => new(Scenario, "version", recipients, []);

    private static ScenarioContext Context(bool sms = false)
    {
        var channel = sms ? NotificationDeliveryChannel.Sms : NotificationDeliveryChannel.Email;
        var definition = new CommunicationDefinition(Scenario.Definition, "Order", Scenario.Target.Kind,
            Scenario.Target.TypeCode, channel, typeof(RecipientTests), sms ? "nohtml.json" : "valid.json", true);
        var template = new CommunicationTemplates([definition]).Get(definition.Code);
        var data = new ScenarioData("Sample", [Tenant], "20.00", "USD", AsOf: new DateOnly(2026, 2, 1));
        return new ScenarioContext(template, new CommunicationProvider(channel, "example", "sender"), data, 1, "version", true);
    }
}
