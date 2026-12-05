using System;
using System.IO;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the persisted last-Vulkan-launch marker used by AUTO.</summary>
public sealed class RendererStateStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "xgrid-renderer-state-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void MissingFile_IsUnknown()
    {
        RendererState state = RendererStateStore.Load(_root);

        Assert.False(state.VulkanFailed);
        Assert.Equal(string.Empty, state.Reason);
    }

    [Fact]
    public void FailedState_RoundTrips()
    {
        RendererStateStore.Save(_root, true, "device initialization failed");

        RendererState state = RendererStateStore.Load(_root);

        Assert.True(state.VulkanFailed);
        Assert.Equal("device initialization failed", state.Reason);
    }

    [Fact]
    public void ReadyState_ClearsTheFailure()
    {
        RendererStateStore.Save(_root, true, "device lost");
        RendererStateStore.Save(_root, false, string.Empty);

        RendererState state = RendererStateStore.Load(_root);

        Assert.False(state.VulkanFailed);
        Assert.Equal(string.Empty, state.Reason);
    }

    [Fact]
    public void InvalidJson_IsUnknown()
    {
        _ = Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "renderer-state.json"), "not json");

        RendererState state = RendererStateStore.Load(_root);

        Assert.False(state.VulkanFailed);
        Assert.Equal(string.Empty, state.Reason);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
