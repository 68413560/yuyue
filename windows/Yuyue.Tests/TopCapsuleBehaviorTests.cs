using Windows.Graphics;
using Xunit;
using Yuyue.UI.Shell;

namespace Yuyue.Tests;

public sealed class TopCapsuleBehaviorTests
{
    private const int MonLeft = 0;
    private const int MonTop = 0;
    private const int MonRight = 1920;
    private const int MonBottom = 1080;

    [Fact]
    public void ScreenState_MaximizedWindow_TriggersDodgeWithoutFullscreen()
    {
        var windows = new[]
        {
            new TopCapsuleWindowSnapshot(
                Left: -8, Top: -8, Right: 1928, Bottom: 1048,
                ClassName: "Chrome_WidgetWin_1",
                IsZoomed: true, IsFramed: true, IsTopmost: false, IsSnapped: false),
        };

        var state = TopCapsuleScreenState.EvaluateScreenState(windows, MonLeft, MonTop, MonRight, MonBottom);
        Assert.False(state.IsFullscreen);
        Assert.True(state.IsMaximizedOrSnapped);
    }

    [Fact]
    public void ScreenState_TopCenterSnappedHalf_TriggersDodge()
    {
        var windows = new[]
        {
            new TopCapsuleWindowSnapshot(
                Left: 0, Top: 0, Right: 960, Bottom: 1040,
                ClassName: "ApplicationFrameWindow",
                IsZoomed: false, IsFramed: true, IsTopmost: false, IsSnapped: true),
        };

        var state = TopCapsuleScreenState.EvaluateScreenState(windows, MonLeft, MonTop, MonRight, MonBottom);
        Assert.False(state.IsFullscreen);
        Assert.True(state.IsMaximizedOrSnapped);
    }

    [Fact]
    public void ScreenState_BottomOrFarSideSnapped_DoesNotDodgeTopCenter()
    {
        var windows = new[]
        {
            new TopCapsuleWindowSnapshot(
                Left: 0, Top: 540, Right: 1920, Bottom: 1040,
                ClassName: "Notepad",
                IsZoomed: false, IsFramed: true, IsTopmost: false, IsSnapped: true),
            new TopCapsuleWindowSnapshot(
                Left: 0, Top: 0, Right: 600, Bottom: 1040,
                ClassName: "Notepad",
                IsZoomed: false, IsFramed: true, IsTopmost: false, IsSnapped: true),
        };

        var state = TopCapsuleScreenState.EvaluateScreenState(windows, MonLeft, MonTop, MonRight, MonBottom);
        Assert.False(state.IsFullscreen);
        Assert.False(state.IsMaximizedOrSnapped);
    }

    [Fact]
    public void ScreenState_SmallDialogOverMaximized_StillDodges()
    {
        var windows = new[]
        {
            new TopCapsuleWindowSnapshot(
                Left: 640, Top: 320, Right: 1280, Bottom: 720,
                ClassName: "#32770",
                IsZoomed: false, IsFramed: true, IsTopmost: false, IsSnapped: false),
            new TopCapsuleWindowSnapshot(
                Left: 0, Top: 0, Right: 1920, Bottom: 1040,
                ClassName: "Chrome_WidgetWin_1",
                IsZoomed: true, IsFramed: true, IsTopmost: false, IsSnapped: false),
        };

        var state = TopCapsuleScreenState.EvaluateScreenState(windows, MonLeft, MonTop, MonRight, MonBottom);
        Assert.False(state.IsFullscreen);
        Assert.True(state.IsMaximizedOrSnapped);
    }

    [Fact]
    public void ScreenState_BorderlessAndF11BrowserFullscreen_TriggerFullscreenHide()
    {
        var borderlessGame = new[]
        {
            new TopCapsuleWindowSnapshot(
                Left: 0, Top: 0, Right: 1920, Bottom: 1080,
                ClassName: "GameWindow",
                IsZoomed: false, IsFramed: false, IsTopmost: false, IsSnapped: false),
        };
        var state1 = TopCapsuleScreenState.EvaluateScreenState(borderlessGame, MonLeft, MonTop, MonRight, MonBottom);
        Assert.True(state1.IsFullscreen);

        // Browser F11 pressed from maximized keeps IsZoomed=true while dropping WS_CAPTION|WS_THICKFRAME.
        var browserF11 = new[]
        {
            new TopCapsuleWindowSnapshot(
                Left: 0, Top: 0, Right: 1920, Bottom: 1080,
                ClassName: "Chrome_WidgetWin_1",
                IsZoomed: true, IsFramed: false, IsTopmost: false, IsSnapped: false),
        };
        var state2 = TopCapsuleScreenState.EvaluateScreenState(browserF11, MonLeft, MonTop, MonRight, MonBottom);
        Assert.True(state2.IsFullscreen);
    }

    [Fact]
    public void ScreenState_SmallTopmostPip_DoesNotCancelFullscreenBehindIt()
    {
        var windows = new[]
        {
            new TopCapsuleWindowSnapshot(
                Left: 1480, Top: 740, Right: 1880, Bottom: 980,
                ClassName: "Chrome_WidgetWin_1",
                IsZoomed: false, IsFramed: false, IsTopmost: true, IsSnapped: false),
            new TopCapsuleWindowSnapshot(
                Left: 0, Top: 0, Right: 1920, Bottom: 1080,
                ClassName: "MediaPlayerWindow",
                IsZoomed: false, IsFramed: false, IsTopmost: false, IsSnapped: false),
        };

        var state = TopCapsuleScreenState.EvaluateScreenState(windows, MonLeft, MonTop, MonRight, MonBottom);
        Assert.True(state.IsFullscreen);
    }

    [Fact]
    public void ScreenState_ShowDesktopRaised_MasksObscuredWindowsBelow()
    {
        var windows = new[]
        {
            new TopCapsuleWindowSnapshot(
                Left: 0, Top: 0, Right: 1920, Bottom: 1080,
                ClassName: "WorkerW",
                IsZoomed: false, IsFramed: false, IsTopmost: false, IsSnapped: false),
            new TopCapsuleWindowSnapshot(
                Left: 0, Top: 0, Right: 1920, Bottom: 1080,
                ClassName: "GameWindow",
                IsZoomed: false, IsFramed: false, IsTopmost: false, IsSnapped: false),
            new TopCapsuleWindowSnapshot(
                Left: 0, Top: 0, Right: 1920, Bottom: 1040,
                ClassName: "Chrome_WidgetWin_1",
                IsZoomed: true, IsFramed: true, IsTopmost: false, IsSnapped: false),
        };

        var state = TopCapsuleScreenState.EvaluateScreenState(windows, MonLeft, MonTop, MonRight, MonBottom);
        Assert.False(state.IsFullscreen);
        Assert.False(state.IsMaximizedOrSnapped);
    }

    [Fact]
    public void HoverDwell_FiresOnceAfterDelay_AndRespectsBlockUntilLeave()
    {
        var dwell = new TopCapsuleHoverDwell();

        Assert.False(dwell.Update(inside: true, nowMs: 1000, dwellMs: 180));
        Assert.False(dwell.Update(inside: true, nowMs: 1120, dwellMs: 180));
        Assert.True(dwell.Update(inside: true, nowMs: 1180, dwellMs: 180));
        // Does not fire again while cursor remains inside.
        Assert.False(dwell.Update(inside: true, nowMs: 1400, dwellMs: 180));

        // Manual collapse blocks re-expansion until pointer exits.
        dwell.BlockUntilLeave();
        Assert.True(dwell.IsBlockedUntilLeave);
        Assert.False(dwell.Update(inside: true, nowMs: 1500, dwellMs: 180));
        Assert.False(dwell.Update(inside: true, nowMs: 2500, dwellMs: 180));

        // Leaving clears block and re-arms hover dwell.
        Assert.False(dwell.Update(inside: false, nowMs: 2600, dwellMs: 180));
        Assert.False(dwell.IsBlockedUntilLeave);
        Assert.False(dwell.Update(inside: true, nowMs: 2700, dwellMs: 180));
        Assert.True(dwell.Update(inside: true, nowMs: 2880, dwellMs: 180));
    }

    [Fact]
    public void HoverZone_ExtendsToMonitorTopForFloatingAndSlimStates()
    {
        // Floating pill offset 8px below monitor top (y=8..40): top-edge slam at y=0 hits hover zone.
        Assert.True(TopCapsuleHoverDwell.IsPointInTopHoverZone(
            px: 960, py: 0,
            winLeft: 860, winTop: 8, winRight: 1060, winBottom: 40,
            monitorTop: 0));

        // Outside horizontally or below bottom misses hover zone.
        Assert.False(TopCapsuleHoverDwell.IsPointInTopHoverZone(
            px: 700, py: 0,
            winLeft: 860, winTop: 8, winRight: 1060, winBottom: 40,
            monitorTop: 0));
        Assert.False(TopCapsuleHoverDwell.IsPointInTopHoverZone(
            px: 960, py: 80,
            winLeft: 860, winTop: 8, winRight: 1060, winBottom: 40,
            monitorTop: 0));
    }

    [Fact]
    public void ShapeGeometry_ClampRadii_PreventsSelfIntersection()
    {
        var (sCompact, rCompact) = TopCapsuleShapeGeometry.ClampRadii(188, 30, 12, 14);
        Assert.Equal(12.0, sCompact);
        Assert.Equal(14.0, rCompact);
        Assert.True(sCompact + rCompact <= 30.0);

        // Ultra-slim bar clamps gracefully without negative segments.
        var (sSlim, rSlim) = TopCapsuleShapeGeometry.ClampRadii(148, 8, 12, 14);
        Assert.True(sSlim >= 0.0 && rSlim >= 0.0);
        Assert.True(sSlim + rSlim <= 8.0 + 1e-6);

        // Zero-shoulder mode preserves bottom corner radius up to height.
        var (sNone, rNone) = TopCapsuleShapeGeometry.ClampRadii(148, 8, 0, 5);
        Assert.Equal(0.0, sNone);
        Assert.Equal(5.0, rNone);
    }

    [Fact]
    public void ScreenState_OwnProcessMaximizedWindow_DoesNotSelfDodge()
    {
        var ownMaximized = new[]
        {
            new TopCapsuleWindowSnapshot(
                Left: -8, Top: -8, Right: 1928, Bottom: 1048,
                ClassName: "WinUIDesktopWin32WindowClass",
                IsZoomed: true, IsFramed: true, IsTopmost: false, IsSnapped: false,
                IsOwnProcess: true),
            new TopCapsuleWindowSnapshot(
                Left: -8, Top: -8, Right: 1928, Bottom: 1048,
                ClassName: "Chrome_WidgetWin_1",
                IsZoomed: true, IsFramed: true, IsTopmost: false, IsSnapped: false,
                IsOwnProcess: false),
        };

        var state = TopCapsuleScreenState.EvaluateScreenState(ownMaximized, MonLeft, MonTop, MonRight, MonBottom);
        Assert.False(state.IsFullscreen);
        Assert.False(state.IsMaximizedOrSnapped);

        // When a third-party maximized app is in front of Yuyue, dodge activates normally.
        var thirdPartyFront = new[] { ownMaximized[1], ownMaximized[0] };
        var state2 = TopCapsuleScreenState.EvaluateScreenState(thirdPartyFront, MonLeft, MonTop, MonRight, MonBottom);
        Assert.False(state2.IsFullscreen);
        Assert.True(state2.IsMaximizedOrSnapped);
    }

    [Fact]
    public void EnvelopeLayout_CentersCapsuleAndPreservesTopOffsetsAcrossDpi()
    {
        var monitor = new RectInt32(0, 0, 2560, 1440);
        // 200% DPI hanging notch (164 body + 24 shoulders = 188 dip, 30 dip tall)
        var notch = TopCapsuleShapeGeometry.ComputeEnvelopeLayout(
            monitor, scale: 2.0, capsuleTotalWidthDip: 188.0, capsuleHeightDip: 30.0, shoulderDip: 12.0, topOffsetDip: 0.0);

        Assert.Equal(0, notch.EnvelopeY);
        Assert.Equal(0, notch.CapsuleOffsetY);
        Assert.Equal(0, notch.ScreenTop);
        Assert.Equal(24, notch.ShoulderPx);
        Assert.Equal(376, notch.CapsuleWidth);
        Assert.Equal(60, notch.CapsuleHeight);
        // Horizontally centered on 2560px display
        Assert.Equal(1280, (notch.ScreenLeft + notch.ScreenRight) / 2);

        // Floating pill offset 8 dip below monitor top
        var floating = TopCapsuleShapeGeometry.ComputeEnvelopeLayout(
            monitor, scale: 1.5, capsuleTotalWidthDip: 184.0, capsuleHeightDip: 32.0, shoulderDip: 0.0, topOffsetDip: 8.0);
        Assert.Equal(0, floating.EnvelopeY);
        Assert.Equal(12, floating.CapsuleOffsetY);
        Assert.Equal(12, floating.ScreenTop);
        Assert.Equal(0, floating.ShoulderPx);
        Assert.Equal(1280, (floating.ScreenLeft + floating.ScreenRight) / 2);
    }
}
