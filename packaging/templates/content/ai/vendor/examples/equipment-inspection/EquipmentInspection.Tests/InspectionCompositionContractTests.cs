using System.Text.Json;
using EquipmentInspection.Definitions;
using EquipmentInspection.Runtime;
using Microsoft.Extensions.DependencyInjection;
using NGB.Communications.Delivery;
using NGB.Contracts.Reporting;
using NGB.Core.WorkCenter;
using NGB.Definitions;
using NGB.Definitions.Communications;
using NGB.Definitions.Documents.Relationships;
using NGB.Definitions.WorkCenter;
using NGB.Tools.Exceptions;
using Xunit;

namespace EquipmentInspection.Tests;

public sealed class InspectionCompositionContractTests
{
    [Fact]
    public void Inspection_summary_exposes_the_registered_dataset_in_its_definition()
    {
        var source = new InspectionReportDefinitions();
        var definition = Assert.Single(source.GetDefinitions());
        var dataset = Assert.Single(source.GetDatasets());

        Assert.Equal(InspectionReports.Summary, definition.ReportCode);
        Assert.Equal(InspectionReports.Summary, dataset.DatasetCode);
        Assert.Equal(["inspection_id", "inspection_display", "inspection_date", "equipment_id", "result"],
            dataset.Fields!.Select(field => field.Code));
        var measure = Assert.Single(dataset.Measures!);
        Assert.Equal("inspection_count", measure.Code);
        Assert.Equal([ReportAggregationKind.Count], measure.SupportedAggregations);

        Assert.NotNull(definition.Dataset);
        Assert.True(JsonElement.DeepEquals(
            JsonSerializer.SerializeToElement(dataset),
            JsonSerializer.SerializeToElement(definition.Dataset)),
            "The report definition and registered dataset expose different metadata.");
    }

    [Fact]
    public void Inspection_communications_preserve_review_and_require_explicit_email()
    {
        var preferences = new InspectionWorkCenterDefinitions().GetDefinitions();
        var review = preferences.Single(x => x.Code == InspectionWorkCenterDefinitions.ReviewCode);
        var notice = preferences.Single(x => x.Code == InspectionWorkCenterDefinitions.NotificationCode);
        Assert.True(review.IsMandatory);
        Assert.Contains(NotificationChannel.InApp, notice.SupportedChannels);
        Assert.Equal(NotificationChannelMode.DisabledByDefault, notice.ExternalChannels[NotificationDeliveryChannel.Email]);
        var resources = typeof(InspectionCommunications).Assembly.GetManifestResourceNames();
        Assert.Contains("Inspection.Output.Document.xlsx", resources);
        Assert.Contains("EquipmentInspection.Runtime.Inspection.email.json", resources);
        Assert.Contains("EquipmentInspection.Runtime.Inspection.email.html", resources);
    }

    [Fact]
    public void Inspection_report_uses_an_external_channel_with_a_subject_and_workbook_support()
    {
        var services = new ServiceCollection();
        InspectionCommunications.Register(services);
        var registration = Assert.Single(services, item => item.ServiceType == typeof(CommunicationDefinition));
        var definition = Assert.IsType<CommunicationDefinition>(registration.ImplementationInstance);
        Assert.Equal(EquipmentDefinitions.InspectionCode, definition.TypeCode);
        Assert.Equal(InspectionCommunications.Code, definition.Code);
        Assert.True(definition.PrintDocument);

        var channel = ExternalChannelAttribute.For(definition.Channel);
        Assert.NotNull(channel);
        Assert.True(channel.SupportsAttachments);
        Assert.True(channel.RequiresSubject);
        Assert.True(channel.RequiresHtml);
        Assert.False(channel.PrivateDestination);
        Assert.True(definition.AllowCustomRecipient);
        Assert.True(channel.IsValidAddress("inspector@example.test"));
        Assert.False(channel.IsValidAddress("invalid"));
    }

    [Fact]
    public void Extension_preserves_document_metadata_and_refuses_conflicting_bindings()
    {
        var builder = new DefinitionsBuilder();
        new EquipmentDefinitions().Contribute(builder);
        var original = builder.Build().GetDocument(EquipmentDefinitions.InspectionCode);
        new InspectionRuntimeDefinitions().Contribute(builder);
        builder.ExtendDocument(EquipmentDefinitions.InspectionCode,
            document => document.AddPostValidator<InspectionPostValidator>());
        var extended = builder.Build().GetDocument(EquipmentDefinitions.InspectionCode);
        Assert.Same(original.Metadata, extended.Metadata);
        Assert.Equal(original.TypeCode, extended.TypeCode);
        Assert.Equal([typeof(InspectionPostValidator), typeof(ReinspectionSourceValidator)], extended.PostValidatorTypes);
        Assert.Equal(typeof(InspectionNumberingPolicy), extended.NumberingPolicyType);
        Assert.Throws<NgbConfigurationViolationException>(() => builder.ExtendDocument(EquipmentDefinitions.InspectionCode,
            document => document.NumberingPolicy<object>()));
        Assert.Throws<NgbConfigurationViolationException>(() => builder.ExtendDocument(EquipmentDefinitions.InspectionCode,
            document => document.Metadata(original.Metadata)));
        Assert.Throws<NgbConfigurationViolationException>(() => builder.ExtendDocument("example.missing", _ => { }));
        var numbering = new InspectionNumberingPolicy();
        Assert.Equal(EquipmentDefinitions.InspectionCode, numbering.TypeCode);
        Assert.True(numbering.EnsureNumberOnCreateDraft);
        Assert.False(numbering.EnsureNumberOnPost);
    }

    [Fact]
    public void Derivation_direction_cardinality_and_identity_are_explicit_and_duplicate_definitions_are_rejected()
    {
        var builder = new DefinitionsBuilder();
        new EquipmentDefinitions().Contribute(builder);
        new InspectionDerivationDefinitions().Contribute(builder);
        var registry = builder.Build();
        var relationship = registry.GetDocumentRelationshipType(InspectionDerivationDefinitions.RelationshipCode);
        Assert.Equal(DocumentRelationshipCardinality.ManyToOne, relationship.Cardinality);
        Assert.False(relationship.IsBidirectional);
        Assert.Equal(1, relationship.MaxOutgoingPerFrom);
        Assert.Null(relationship.MaxIncomingPerTo);
        Assert.Equal(EquipmentDefinitions.InspectionCode, Assert.Single(relationship.AllowedFromTypeCodes!));
        Assert.Equal(EquipmentDefinitions.InspectionCode, Assert.Single(relationship.AllowedToTypeCodes!));
        var derivation = registry.GetDocumentDerivation(InspectionDerivationDefinitions.ActionCode);
        Assert.Equal(EquipmentDefinitions.InspectionCode, derivation.FromTypeCode);
        Assert.Equal(EquipmentDefinitions.InspectionCode, derivation.ToTypeCode);
        Assert.Equal([relationship.Code, "created_from"], derivation.RelationshipCodes);
        Assert.Null(derivation.HandlerType);
        Assert.Throws<NgbConfigurationViolationException>(() => new InspectionDerivationDefinitions().Contribute(builder));
        Assert.Throws<NgbConfigurationViolationException>(() =>
            builder.AddDocumentDerivation(InspectionDerivationDefinitions.ActionCode, _ => { }));

        builder.ExtendDocumentRelationshipType(relationship.Code, item => item.Name("Original inspection"));
        builder.ExtendDocumentDerivation(derivation.Code, item => item.Name("Schedule reinspection"));
        var extended = builder.Build();
        var extendedRelationship = extended.GetDocumentRelationshipType(relationship.Code);
        Assert.Equal("Original inspection", extendedRelationship.Name);
        Assert.Equal(relationship.Cardinality, extendedRelationship.Cardinality);
        Assert.Equal(relationship.AllowedFromTypeCodes, extendedRelationship.AllowedFromTypeCodes);
        Assert.Equal(relationship.AllowedToTypeCodes, extendedRelationship.AllowedToTypeCodes);
        var extendedDerivation = extended.GetDocumentDerivation(derivation.Code);
        Assert.Equal("Schedule reinspection", extendedDerivation.Name);
        Assert.Equal(derivation.FromTypeCode, extendedDerivation.FromTypeCode);
        Assert.Equal(derivation.ToTypeCode, extendedDerivation.ToTypeCode);
        Assert.Equal(derivation.RelationshipCodes, extendedDerivation.RelationshipCodes);
        Assert.Throws<NgbConfigurationViolationException>(() =>
            builder.ExtendDocumentRelationshipType("example.missing", _ => { }));
        Assert.Throws<NgbConfigurationViolationException>(() =>
            builder.ExtendDocumentDerivation("example.missing", _ => { }));
    }
}
