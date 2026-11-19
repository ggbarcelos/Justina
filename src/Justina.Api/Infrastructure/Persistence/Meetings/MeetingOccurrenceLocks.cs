using Justina.Api.Features.Scheduling;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Infrastructure.Persistence.Meetings;

internal static class MeetingOccurrenceLocks
{
    public static Task<MeetingEntity> LockMeetingAsync(JustinaDbContext db, Guid meetingId, CancellationToken ct) =>
        db.Meetings.FromSql($"SELECT * FROM justina.meetings WHERE id = {meetingId} FOR UPDATE").SingleAsync(ct);

    public static async Task LockIdentityAsync(JustinaDbContext db, Guid userId, Guid adminUserId, Guid sessionId, CancellationToken ct)
    {
        await db.Database.SqlQuery<Guid>($"SELECT \"Id\" AS \"Value\" FROM justina.identity_users WHERE \"Id\" = {userId} FOR UPDATE").SingleOrDefaultAsync(ct);
        await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM justina.admin_users WHERE id = {adminUserId} FOR UPDATE").SingleOrDefaultAsync(ct);
        await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM justina.auth_sessions WHERE id = {sessionId} FOR UPDATE").SingleOrDefaultAsync(ct);
    }
}
