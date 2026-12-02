using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using XGrid.Core.Xemu;
using Xunit;

namespace XGrid.Core.Tests;

/// <summary>Pins the shell-side event model: severity and log formatting.</summary>
public sealed class CoreEventTests
{
    [Fact]
    public void Format_PrefixesTheSubsystem()
    {
        var coreEvent = Create(CoreEventLevel.Info, "nv2a", "renderer ready");

        Assert.Equal("[core:nv2a] renderer ready", coreEvent.Format());
    }

    [Fact]
    public void Format_FallsBackToCoreWhenTheSubsystemIsEmpty()
    {
        Assert.Equal("[core:core] message", Create(CoreEventLevel.Info, "", "message").Format());
    }

    [Fact]
    public void Severity_MapsTheNativeLevels()
    {
        Assert.False(Create(CoreEventLevel.Info, "core", "x").IsError);
        Assert.False(Create(CoreEventLevel.Info, "core", "x").IsWarning);

        Assert.True(Create(CoreEventLevel.Warning, "core", "x").IsWarning);
        Assert.False(Create(CoreEventLevel.Warning, "core", "x").IsError);

        Assert.True(Create(CoreEventLevel.Error, "core", "x").IsError);
        Assert.False(Create(CoreEventLevel.Error, "core", "x").IsWarning);
    }

    [Fact]
    public void NativeLayout_MatchesTheCoreEventStruct()
    {
        Type? native = typeof(XemuInProcessCore).GetNestedType(
            "NativeEvent",
            BindingFlags.NonPublic);

        Assert.NotNull(native);
        // 16 bytes of header, 8-byte timestamp, 8 bytes of value/reserved,
        // 24-byte subsystem and 256-byte message.
        Assert.Equal(312, Marshal.SizeOf(native));
    }

    [Fact]
    public void Parse_ReadsTheWireFields()
    {
        const string json = """
            [{"version":1,"sequence":2,"timestampMs":1234,"type":0,
              "level":1,"value":5,"subsystem":"core","message":"hello"}]
            """;

        CoreEvent coreEvent = Assert.Single(CoreEventJson.Parse(json));

        Assert.Equal(1u, coreEvent.Version);
        Assert.Equal(2u, coreEvent.Sequence);
        Assert.Equal(1234ul, coreEvent.TimestampMs);
        Assert.Equal(CoreEventType.Log, coreEvent.Type);
        Assert.Equal(CoreEventLevel.Warning, coreEvent.Level);
        Assert.Equal(5, coreEvent.Value);
        Assert.Equal(CoreEventCode.None, coreEvent.Code);
        Assert.Equal("core", coreEvent.Subsystem);
        Assert.Equal("hello", coreEvent.Message);
    }

    [Fact]
    public void Parse_ReadsTheStableCode()
    {
        const string json = """
            [{"version":1,"sequence":3,"timestampMs":1234,"type":2,
              "level":1,"value":1,"code":2,"subsystem":"renderer",
              "message":"fallback"}]
            """;

        CoreEvent coreEvent = Assert.Single(CoreEventJson.Parse(json));

        Assert.Equal(CoreEventCode.RendererFallback, coreEvent.Code);
        Assert.Equal(1, coreEvent.Value);
    }

    [Fact]
    public void Config_HasTheWireTypeTheCoreUses()
    {
        Assert.Equal(4u, CoreEventType.Config);
    }

    [Fact]
    public void Parse_ReturnsNoEventsForAnEmptyArray()
    {
        Assert.Empty(CoreEventJson.Parse("[]"));
    }

    [Fact]
    public void Parse_RejectsANonArrayPayload()
    {
        Assert.Throws<JsonException>(() => CoreEventJson.Parse("{}"));
    }

    private static CoreEvent Create(uint level, string subsystem, string message)
    {
        return new CoreEvent(1, CoreEventType.Log, level, 7, 1234, 0,
            CoreEventCode.None, subsystem, message);
    }
}
