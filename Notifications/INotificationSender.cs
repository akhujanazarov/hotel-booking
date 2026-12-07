
namespace HotelBooking.Notifications;

public interface INotificationSender
{
    void SendConfirmation(Confirmation confirmation);
}
