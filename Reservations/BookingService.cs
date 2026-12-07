using HotelBooking.Rooms;
using HotelBooking.Notifications;
namespace HotelBooking.Reservations;

public class BookingService(IRoomCatalog rooms, IReservationStore store, INotificationSender email, int slowStepMs = 0)
{
    public IReadOnlyList<Room> FindFreeRooms(DateRange stay) => rooms.All().Where(room => !store.HasOverlap(room, stay)).ToArray();
    public Reservation? FindReservation(string id) => store.Find(id);
    public BookingResult Reserve(Guest guest, Room room, DateRange stay)
    {
        if (!stay.IsValid())
            return new("InvalidDates");
        if (store.HasOverlap(room, stay))
            return new("Unavailable");
        Thread.Sleep(slowStepMs); // Teaching delay: both requests may pass the pre-check.
        var reservation = new Reservation(store.NextReservationId(), guest, room, stay);
        try
        {
            store.Save(reservation);
        }
        catch (OverlapRejectedException) { return new("Unavailable"); }
        try
        {
            email.SendConfirmation(new Confirmation(reservation.Id, guest.Email, room.Number, stay.CheckIn, stay.CheckOut));
        }
        catch (Exception) { return new("Accepted", reservation.Id, NotificationFailed: true); }
        return new("Accepted", reservation.Id);
    }
    public bool Cancel(string id) => store.Find(id)?.Cancel() ?? false;
}


