using System;
using System.Text.Json;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the Discord Rich Presence payload: title, title id, elapsed time and pause state.</summary>
public sealed class DiscordPresenceTests
{
    [Fact]
    public void BuildActivity_ContainsOnlyThePublicActivityFields()
    {
        var started = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        var activity = new DiscordActivity("Halo - Combat Evolved", 0x4D530004, Paused: false, started);

        string json = DiscordPresencePayload.BuildActivity(1234, "nonce-1", activity);

        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        Assert.Equal("SET_ACTIVITY", root.GetProperty("cmd").GetString());
        Assert.Equal("nonce-1", root.GetProperty("nonce").GetString());
        JsonElement args = root.GetProperty("args");
        Assert.Equal(1234, args.GetProperty("pid").GetInt32());
        JsonElement payload = args.GetProperty("activity");
        Assert.Equal("Halo - Combat Evolved", payload.GetProperty("details").GetString());
        Assert.Equal("Running - Title ID 4D530004", payload.GetProperty("state").GetString());
        Assert.Equal(started.ToUnixTimeSeconds(), payload.GetProperty("timestamps").GetProperty("start").GetInt64());
        Assert.Equal("xgrid", payload.GetProperty("assets").GetProperty("large_image").GetString());
        Assert.True(payload.GetProperty("instance").GetBoolean());
        Assert.DoesNotContain("C:\\\\", json, StringComparison.Ordinal);
        Assert.DoesNotContain(".iso", json, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildActivity_ShowsPausedStateAndClampsLongTitles()
    {
        string title = new string('A', 300);
        var activity = new DiscordActivity(title, 0, Paused: true, DateTimeOffset.UnixEpoch);

        string json = DiscordPresencePayload.BuildActivity(7, "n", activity);

        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement payload = document.RootElement.GetProperty("args").GetProperty("activity");
        Assert.Equal(DiscordPresencePayload.MaxTextLength, payload.GetProperty("details").GetString()!.Length);
        Assert.Equal("Paused", payload.GetProperty("state").GetString());
    }

    [Fact]
    public void BuildActivity_StripsControlCharactersAndUsesDashboardFallback()
    {
        var activity = new DiscordActivity("Line\nBreak\tTitle", 0, Paused: false, DateTimeOffset.UnixEpoch);
        string json = DiscordPresencePayload.BuildActivity(7, "n", activity);
        using (JsonDocument document = JsonDocument.Parse(json))
        {
            Assert.Equal("LineBreakTitle", document.RootElement.GetProperty("args").GetProperty("activity")
                .GetProperty("details").GetString());
        }

        var blank = new DiscordActivity("  ", 0, Paused: false, DateTimeOffset.UnixEpoch);
        using JsonDocument blankDocument = JsonDocument.Parse(
            DiscordPresencePayload.BuildActivity(7, "n", blank));
        Assert.Equal("Xbox Dashboard", blankDocument.RootElement.GetProperty("args")
            .GetProperty("activity").GetProperty("details").GetString());
    }

    [Fact]
    public void BuildClear_SetsActivityToNull()
    {
        using JsonDocument document = JsonDocument.Parse(DiscordPresencePayload.BuildClear(42, "clear"));
        JsonElement args = document.RootElement.GetProperty("args");
        Assert.Equal(42, args.GetProperty("pid").GetInt32());
        Assert.Equal(JsonValueKind.Null, args.GetProperty("activity").ValueKind);
        Assert.Equal("clear", document.RootElement.GetProperty("nonce").GetString());
    }

    [Fact]
    public void BuildHandshake_UsesVersionOne()
    {
        using JsonDocument document = JsonDocument.Parse(DiscordPresencePayload.BuildHandshake("12345"));
        Assert.Equal(1, document.RootElement.GetProperty("v").GetInt32());
        Assert.Equal("12345", document.RootElement.GetProperty("client_id").GetString());
    }

    [Fact]
    public void BuildHandshake_RejectsANonNumericClientId()
    {
        Assert.Throws<ArgumentException>(() => DiscordPresencePayload.BuildHandshake("XGrid"));
        Assert.Throws<ArgumentException>(() => DiscordPresencePayload.BuildHandshake("12345abc"));
    }

    [Fact]
    public void ClientId_RequiresANumericEnvironmentValue()
    {
        string? previous = Environment.GetEnvironmentVariable("XGRID_DISCORD_CLIENT_ID");
        try
        {
            Environment.SetEnvironmentVariable("XGRID_DISCORD_CLIENT_ID", null);
            Assert.Null(DiscordPresence.ClientId);
            Environment.SetEnvironmentVariable("XGRID_DISCORD_CLIENT_ID", "XGrid");
            Assert.Null(DiscordPresence.ClientId);
            Environment.SetEnvironmentVariable("XGRID_DISCORD_CLIENT_ID", " 123456789012345678 ");
            Assert.Equal("123456789012345678", DiscordPresence.ClientId);
        }
        finally
        {
            Environment.SetEnvironmentVariable("XGRID_DISCORD_CLIENT_ID", previous);
        }
    }
}
