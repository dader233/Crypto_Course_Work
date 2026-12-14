using Messenger.Server.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Messenger.Server.Rooms;

internal static class RoomRowLock
{
    public static async Task<Room?> FindAsync(
        MessengerDbContext database,
        Guid roomId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM rooms WHERE room_id = {roomId} FOR UPDATE",
            cancellationToken);
        return await database.Rooms.SingleOrDefaultAsync(
            room => room.Id == roomId,
            cancellationToken);
    }
}
