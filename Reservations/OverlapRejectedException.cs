namespace HotelBooking.Reservations;

public sealed class OverlapRejectedException(Exception? inner = null)
    : Exception("The room is booked for at least one night of this stay.", inner);
