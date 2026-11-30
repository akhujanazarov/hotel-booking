namespace HotelBooking.Notifications;

// One consistent snapshot; Queued excludes jobs currently being sent.
public sealed record NotificationCounts(long Accepted, long Rejected, long Completed, int Queued);
