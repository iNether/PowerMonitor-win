// SPDX-License-Identifier: GPL-2.0-or-later
using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class TaskbarLayoutTests
{
    static readonly PixelRect Bar = new(0, 1032, 1920, 1080);
    static readonly PixelRect Notify = new(1700, 1032, 1920, 1080);

    [Fact]
    public void LeftSitsAtTheTaskbarsLeftEnd() =>
        Assert.Equal(8, TaskbarLayout.X(TaskbarText.Left, Bar, Notify, iconsCentred: true, width: 120, scale: 1));

    [Fact]
    public void LeftMovesRightWhenTheStartButtonIsThere() =>
        Assert.Equal(1700 - 120 - 8, TaskbarLayout.X(TaskbarText.Left, Bar, Notify, iconsCentred: false, width: 120, scale: 1));

    [Fact]
    public void RightSitsBesideTheNotificationArea() =>
        Assert.Equal(1700 - 150 - 12, TaskbarLayout.X(TaskbarText.Right, Bar, Notify, iconsCentred: true, width: 150, scale: 1.5));

    [Fact]
    public void RightGuessesWithoutTheNotificationArea() =>
        Assert.Equal(1920 - 320 - 120 - 8, TaskbarLayout.X(TaskbarText.Right, Bar, null, iconsCentred: true, width: 120, scale: 1));

    [Fact]
    public void StripSecondLineShowsPowerInAndOut()
    {
        var r = new Reading { Model = "AC500", Soc = 40, AcIn = 1400, DcIn = 0, AcOut = 309, DcOut = 8 };
        Assert.Equal($"+{Format.Power(1400)}  −{Format.Power(317)}", TrayText.StripPower(r));
        Assert.Equal("", TrayText.StripPower(null));
    }
}
