using HotelBooking.Notifications;
namespace HotelBooking.Notifications.Internal;

public class EmailNotificationSender(double sendSeconds = 0) : INotificationSender
{
    private int sent;
    public int Sent => Volatile.Read(ref sent);
    // Simulation: no real emails or network requests.
    public void SendConfirmation(Confirmation confirmation)
    {
        if (sendSeconds > 0)
            Thread.Sleep(TimeSpan.FromSeconds(sendSeconds));
        Interlocked.Increment(ref sent);
    }
}
