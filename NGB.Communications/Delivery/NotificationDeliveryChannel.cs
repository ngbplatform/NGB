using System.ComponentModel.DataAnnotations;
using NGB.Communications.Providers;

namespace NGB.Communications.Delivery;

public enum NotificationDeliveryChannel
{
    [Display(Name = "In-app")]
    InApp = 1,

    [Display(Name = "Email")]
    [ExternalChannel(typeof(IEmailSender), AddressInputType = "email", SubjectLabel = "Subject", RequiresSubject = true, RequiresHtml = true, SupportsAttachments = true)]
    Email = 2,

    [Display(Name = "SMS")]
    [ExternalChannel(typeof(ISmsSender), AddressInputType = "tel")]
    Sms = 3,

    [Display(Name = "Push")]
    [ExternalChannel(typeof(IPushNotificationSender), SubjectLabel = "Title")]
    Push = 4,

    [Display(Name = "Messenger")]
    [ExternalChannel(typeof(IMessengerSender))]
    Messenger = 5
}
