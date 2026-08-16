using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ShipmentTracking.Api.Tests.Fakes;

// Lets a test slip a competing write in between the service's duplicate check and its
// SaveChanges. Without this the two happen back to back and the race the service
// guards against can't be reproduced — a test that just pre-inserts the row is caught
// by the earlier FindAsync and never reaches the concurrency handling at all.
public class RaceInducingSaveInterceptor : ISaveChangesInterceptor
{
    // Cleared once it fires, so arming it affects exactly the next save.
    public Action? BeforeNextSave { get; set; }

    public ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        var action = BeforeNextSave;
        BeforeNextSave = null;
        action?.Invoke();
        return ValueTask.FromResult(result);
    }
}
