using System.ComponentModel.DataAnnotations;

namespace NGB.Communications.Delivery;

public enum NotificationDeliveryChannel
{
    [Display(Name = "In-app")]
    InApp = 1,

    [Display(Name = "Email")]
    Email = 2,

    [Display(Name = "SMS")]
    Sms = 3,

    [Display(Name = "Push")]
    Push = 4,

    [Display(Name = "Messenger")]
    Messenger = 5
}
