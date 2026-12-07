using Avalonia.Media;
using TabForge.Avalonia.Platform;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: RetainedPicture's look-up of Avalonia's internal drawing members: found in this Avalonia, and a type without them gives no bridge (the
//   pictures are then drawn directly) instead of a TypeInitializationException on every frame.
// Does not own: what a picture draws (ScoreRenderTests and the score picture tests).
// Tests: RetainedPicture.Resolve, RetainedPicture.IsAvailable.
public sealed class RetainedPictureBridgeTests
{
    [Fact]
    public void ThisAvaloniaHasTheMembersAPictureIsRecordedThrough()
    {
        Assert.NotNull(RetainedPicture.Resolve(typeof(global::Avalonia.Skia.Helpers.DrawingContextHelper), typeof(DrawingContext).Assembly));
        Assert.True(RetainedPicture.IsAvailable);
    }

    [Fact]
    public void AMissingMemberGivesNoBridgeAndDoesNotThrow() =>
        Assert.Null(RetainedPicture.Resolve(typeof(object), typeof(object).Assembly));
}
