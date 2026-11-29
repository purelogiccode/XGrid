using System;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins every edge of the power/session lifecycle decisions.</summary>
public sealed class SessionPolicyEdgeTests
{
    [Fact]
    public void ShouldPowerOnAtStartup_RequiresEveryPrecondition()
    {
        var settings = new EmulatorSettings { PowerOnAtStartup = true };

        Assert.True(SessionPolicy.ShouldPowerOnAtStartup(settings, false, false, false));
        Assert.False(SessionPolicy.ShouldPowerOnAtStartup(settings, true, false, false));
        Assert.False(SessionPolicy.ShouldPowerOnAtStartup(settings, false, true, false));
        Assert.False(SessionPolicy.ShouldPowerOnAtStartup(settings, false, false, true));
        Assert.False(SessionPolicy.ShouldPowerOnAtStartup(new EmulatorSettings(), false, false, false));
    }

    [Fact]
    public void ShouldSaveBeforeStop_RequiresARunningSupportedMachine()
    {
        var settings = new EmulatorSettings { SaveStateOnExit = true };

        Assert.True(SessionPolicy.ShouldSaveBeforeStop(settings, true, true));
        Assert.False(SessionPolicy.ShouldSaveBeforeStop(settings, false, true));
        Assert.False(SessionPolicy.ShouldSaveBeforeStop(settings, true, false));
        Assert.False(SessionPolicy.ShouldSaveBeforeStop(new EmulatorSettings(), true, true));
    }

    [Fact]
    public void ShouldCloseAfterStop_HonorsStayOpenAndFaults()
    {
        Assert.True(SessionPolicy.ShouldCloseAfterStop(new EmulatorSettings { StayOpenAfterPowerOff = false }, false));
        Assert.False(SessionPolicy.ShouldCloseAfterStop(new EmulatorSettings { StayOpenAfterPowerOff = true }, false));
        Assert.False(SessionPolicy.ShouldCloseAfterStop(new EmulatorSettings { StayOpenAfterPowerOff = false }, true));
    }

    [Fact]
    public void ShouldResumeAfterStart_OnlyForTheDashboard()
    {
        var settings = new EmulatorSettings { ResumeStateOnStart = true };

        Assert.True(SessionPolicy.ShouldResumeAfterStart(settings, false, true));
        Assert.False(SessionPolicy.ShouldResumeAfterStart(settings, true, true));
        Assert.False(SessionPolicy.ShouldResumeAfterStart(settings, false, false));
        Assert.False(SessionPolicy.ShouldResumeAfterStart(new EmulatorSettings(), false, true));
    }

    [Fact]
    public void Decisions_RejectNullSettings()
    {
        Assert.Throws<ArgumentNullException>(() => SessionPolicy.ShouldPowerOnAtStartup(null!, false, false, false));
        Assert.Throws<ArgumentNullException>(() => SessionPolicy.ShouldSaveBeforeStop(null!, true, true));
        Assert.Throws<ArgumentNullException>(() => SessionPolicy.ShouldCloseAfterStop(null!, false));
        Assert.Throws<ArgumentNullException>(() => SessionPolicy.ShouldResumeAfterStart(null!, false, true));
    }
}
