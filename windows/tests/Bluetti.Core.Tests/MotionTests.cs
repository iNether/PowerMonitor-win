// SPDX-License-Identifier: GPL-2.0-or-later

using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class MotionTests
{
    [Fact]
    public void CurvesStartAndEndInPlace()
    {
        Assert.Equal(0, Motion.Decelerate(0));
        Assert.Equal(1, Motion.Decelerate(1));
        Assert.Equal(0, Motion.Accelerate(-1));
        Assert.Equal(1, Motion.Accelerate(2));
        // The straight line is its own curve.
        Assert.Equal(0.3, Motion.CubicBezier(0, 0, 1, 1, 0.3), 6);
    }

    [Fact]
    public void OpeningSlowsDownAndClosingSpeedsUp()
    {
        // Most of the opening slide is done early on; the close barely moves at first.
        Assert.True(Motion.Decelerate(0.25) > 0.6);
        Assert.True(Motion.Accelerate(0.25) < 0.1);
        double last = 0;
        for (var t = 0.05; t <= 1; t += 0.05)
        {
            Assert.True(Motion.Decelerate(t) >= last);
            last = Motion.Decelerate(t);
        }
    }
}
