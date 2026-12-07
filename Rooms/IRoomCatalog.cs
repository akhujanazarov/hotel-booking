
namespace HotelBooking.Rooms;

public interface IRoomCatalog
{
    IReadOnlyList<Room> All();
}
