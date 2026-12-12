using YXS_NES_Blazor.Server.Services.NES;

namespace YXS_NES_Blazor.Tests.Services;

/// <summary>
/// EmulatorUiState：页面重建后需要恢复的 UI 偏好（缩放、按 ROM 记忆的存档槽位）。
/// </summary>
public sealed class EmulatorUiStateTests
{
    [Fact]
    public void CanvasScale_DefaultsToFit()
    {
        Assert.Equal(0, new EmulatorUiState().CanvasScale);
    }

    [Fact]
    public void CanvasScale_CanBeSet()
    {
        var state = new EmulatorUiState { CanvasScale = 3 };

        Assert.Equal(3, state.CanvasScale);
    }

    [Fact]
    public void GetSlot_UnknownRom_ReturnsZero()
    {
        Assert.Equal(0, new EmulatorUiState().GetSlot("rom-a"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void GetSlot_EmptyRomId_ReturnsZero(string? romId)
    {
        var state = new EmulatorUiState();
        state.SetSlot(romId, 5);

        Assert.Equal(0, state.GetSlot(romId));
    }

    [Fact]
    public void SetSlot_IsRememberedPerRom()
    {
        var state = new EmulatorUiState();
        state.SetSlot("rom-a", 3);
        state.SetSlot("rom-b", 7);

        Assert.Equal(3, state.GetSlot("rom-a"));
        Assert.Equal(7, state.GetSlot("rom-b"));
        Assert.Equal(0, state.GetSlot("rom-c"));
    }

    [Fact]
    public void SetSlot_IsCaseInsensitive()
    {
        var state = new EmulatorUiState();
        state.SetSlot("ROM-A", 4);

        Assert.Equal(4, state.GetSlot("rom-a"));
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(9, 9)]
    [InlineData(10, 9)]
    public void SetSlot_ClampsToValidRange(int input, int expected)
    {
        var state = new EmulatorUiState();
        state.SetSlot("rom-a", input);

        Assert.Equal(expected, state.GetSlot("rom-a"));
    }

    [Fact]
    public void SetSlot_EmptyRomId_IsIgnored()
    {
        var state = new EmulatorUiState();
        state.SetSlot("", 5);

        Assert.Equal(0, state.GetSlot(""));
    }
}
