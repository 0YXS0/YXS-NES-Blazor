using Microsoft.Extensions.Logging.Abstractions;
using YXS_NES_Blazor.Server.Services.Audio;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.Services;

/// <summary>
/// AudioService 主音量会话镜像：导航重建页面后由页面恢复该值，
/// 浏览器端持久化在 localStorage（JS 侧）。
/// </summary>
public sealed class AudioServiceTests
{
    private static AudioService Create() =>
        new(NullLogger<AudioService>.Instance, new FakeNesHostService());

    [Fact]
    public void MasterVolume_DefaultsTo100()
    {
        Assert.Equal(100, Create().MasterVolume);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(30, 30)]
    [InlineData(100, 100)]
    [InlineData(-1, 0)]
    [InlineData(150, 100)]
    public void MasterVolume_IsClampedTo0To100(int input, int expected)
    {
        var service = Create();

        service.MasterVolume = input;

        Assert.Equal(expected, service.MasterVolume);
    }

    [Fact]
    public void MasterVolume_CanBeRestoredAfterSet()
    {
        var service = Create();
        service.MasterVolume = 42;

        Assert.Equal(42, service.MasterVolume);
    }
}
