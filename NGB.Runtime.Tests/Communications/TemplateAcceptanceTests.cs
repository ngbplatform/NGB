using System.Globalization;
using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NGB.Communications.Delivery;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Communications;
using NGB.Definitions.Communications;
using NGB.Runtime.Communications;
using NGB.Runtime.DependencyInjection;
using NGB.Tools.Exceptions;
using Xunit;

namespace NGB.Runtime.Tests.Communications;

public sealed class TemplateAcceptanceTests
{
    private static CommunicationDefinition Definition(string resource)
        => new("case.abc", "Case", BusinessObjectKind.Document, "sample.order",
            NotificationDeliveryChannel.Email, typeof(TemplateAcceptanceTests), resource);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Startup_requires_one_scenario_and_at_most_one_workbook(bool duplicateWorkbook)
    {
        var definition = Definition("valid.json");
        var services = new ServiceCollection();
        services.AddSingleton(new CommunicationTemplates([definition]));
        if (duplicateWorkbook)
        {
            services.AddSingleton(Mock.Of<ICommunicationScenario>(x => x.Code == definition.Code));
            services.AddSingleton(Mock.Of<ICommunicationWorkbook>(x => x.Code == definition.Code));
            services.AddSingleton(Mock.Of<ICommunicationWorkbook>(x => x.Code == definition.Code));
        }

        using var provider = services.BuildServiceProvider();
        Assert.Throws<NgbConfigurationViolationException>(() => provider.ValidateCommunicationDefinitions());
    }

    [Theory]
    [InlineData("missing.json")]
    [InlineData("null.json")]
    [InlineData("missing.json ")]
    [InlineData("wrong.json")]
    [InlineData("break.json")]
    [InlineData("unknown.json")]
    [InlineData("script.json")]
    [InlineData("double.json")]
    [InlineData("empty.json")]
    [InlineData("nohtml.json")]
    [InlineData("undefined.json")]
    public void Unsafe_or_unavailable_resource_is_rejected(string path)
    {
        var create = () => new CommunicationTemplates([Definition(path)]);
        create.Should().Throw<NgbConfigurationViolationException>();
    }

    [Fact]
    public void Text_messages_without_a_subject_use_an_empty_subject()
    {
        var text = Definition("subjectless.json") with { Channel = NotificationDeliveryChannel.Sms };
        new CommunicationTemplates([text]).Get(text.Code).Subject.Should().BeEmpty();
    }

    [Fact]
    public void Rejects_duplicate_ambiguous_and_incompatible_scenarios()
    {
        var valid = Definition("valid.json");
        var duplicate = () => new CommunicationTemplates([valid, valid]);
        duplicate.Should().Throw<NgbConfigurationViolationException>();
        var unknown = () => new CommunicationTemplates([Definition("extra.json")]);
        unknown.Should().Throw<JsonException>();

        foreach (var invalid in new[]
        {
            valid with { Channel = NotificationDeliveryChannel.Sms },
            valid with { Channel = NotificationDeliveryChannel.Push },
            valid with { Label = "" },
            valid with { PrintDocument = true, ReportCode = "sample.report" },
            valid with { Kind = (BusinessObjectKind)1000 },
            valid with { TypeCode = " " },
            valid with { Code = new string('x', 1024) },
            Definition(new string('x', 1024)),
            valid with { Code = "../other" }
        })
        {
            var create = () => new CommunicationTemplates([invalid]);
            create.Should().Throw<NgbConfigurationViolationException>();
        }
    }

    [Theory]
    [InlineData("uk-UA")]
    [InlineData("en-US")]
    [InlineData("ar-EG")]
    public void Unicode_and_business_tokens_render_once_and_user_html_is_escaped(string locale)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(locale);
            var definition = Definition("valid.json");
            var templates = new CommunicationTemplates([definition]);
            var email = templates.Get(definition.Code);
            var period = new PrepareCommunicationDto(new BusinessObjectRef(definition.Kind,
                definition.TypeCode, Guid.NewGuid()), definition.Code, new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31));
            var data = new ScenarioData("Тест {{Amount}}", [], "100.50", "USD", AsOf: new DateOnly(2026, 2, 1));
            email.Render(email.Subject, data, "Іван", period).Should().Be("Hi Іван");
            email.Render(email.Subject, data, " ", period).Should().Be("Hi there");
            email.Render(email.Message, data, null, period).Should()
                .Be("Тест {{Amount}} 100.50 USD 2026-02-01 2026-01-01 2026-01-31");
            var html = email.Html("Тест <b>x</b>\r\n{{Amount}}")!;
            html.Should().NotContain("<b>").And.Contain("<br>");
            WebUtility.HtmlDecode(html).Should().Contain("Тест <b>x</b><br>{{Amount}}");
            var incomplete = () => email.Render(email.Message, data with { Amount = null }, null, period);
            incomplete.Should().Throw<NgbArgumentInvalidException>();
            var sms = new CommunicationTemplates([Definition("nohtml.json") with { Channel = NotificationDeliveryChannel.Sms }]);
            sms.Get(definition.Code).Html("text").Should().BeNull();
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
