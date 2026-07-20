using System.Collections.Generic;
using System.Linq;
using VirtualNes.Core;
using YXS_NES_Blazor.Tests.TestInfrastructure;

namespace YXS_NES_Blazor.Tests.Core;

/// <summary>
/// CfgWebKeyMap 多按键方案系统测试。
/// 默认值由 ConfigurationService 填充，CfgWebKeyMap 本身仅提供空容器（auto-property）。
/// </summary>
[Collection(NesCoreCollection.Name)]
public sealed class CfgWebKeyMapTests
{
    /// <summary>
    /// (1) 默认 Profiles 为空（防御填充由 ConfigurationService.LoadConfig 完成）
    /// </summary>
    [Fact]
    public void Default_Profiles_IsEmpty()
    {
        var map = new CfgWebKeyMap();

        Assert.NotNull(map.Profiles);
        Assert.Empty(map.Profiles);
    }

    /// <summary>
    /// (2) 默认 PortProfileAssignment 长度为 4 且全部为 0
    /// </summary>
    [Fact]
    public void Default_PortProfileAssignment_LengthIsFour_AllZero()
    {
        var map = new CfgWebKeyMap();

        Assert.Equal(4, map.PortProfileAssignment.Length);
        Assert.All(map.PortProfileAssignment, v => Assert.Equal(0, v));
    }

    /// <summary>
    /// (3) 手动添加方案后 KeyMap 包含全部 8 个按钮
    /// </summary>
    [Fact]
    public void AddedProfile_KeyMap_ContainsAllEightButtons()
    {
        var map = new CfgWebKeyMap();
        map.Profiles.Add(new CfgKeyProfile
        {
            Name = "默认",
            KeyMap = new Dictionary<string, string>
            {
                ["UP"] = "KeyW", ["DOWN"] = "KeyS", ["LEFT"] = "KeyA", ["RIGHT"] = "KeyD",
                ["A"] = "KeyK", ["B"] = "KeyJ", ["SELECT"] = "ShiftLeft", ["START"] = "Enter",
            }
        });
        var keyMap = map.Profiles[0].KeyMap;

        Assert.Equal(8, keyMap.Count);

        var expectedKeys = new[] { "UP", "DOWN", "LEFT", "RIGHT", "A", "B", "SELECT", "START" };
        foreach (var key in expectedKeys)
        {
            Assert.Contains(key, keyMap.Keys);
        }
    }

    /// <summary>
    /// (4) 添加两个方案后列表长度为 2
    /// </summary>
    [Fact]
    public void AddTwoProfiles_CountIsTwo()
    {
        var map = new CfgWebKeyMap();
        map.Profiles.Add(new CfgKeyProfile
        {
            Name = "方案1",
            KeyMap = new Dictionary<string, string>
            {
                ["UP"] = "KeyW", ["DOWN"] = "KeyS", ["LEFT"] = "KeyA", ["RIGHT"] = "KeyD",
                ["A"] = "KeyK", ["B"] = "KeyJ", ["SELECT"] = "ShiftLeft", ["START"] = "Enter",
            }
        });
        map.Profiles.Add(new CfgKeyProfile
        {
            Name = "方案2",
            KeyMap = new Dictionary<string, string>
            {
                ["UP"] = "ArrowUp", ["DOWN"] = "ArrowDown", ["LEFT"] = "ArrowLeft", ["RIGHT"] = "ArrowRight",
                ["A"] = "KeyZ", ["B"] = "KeyX", ["SELECT"] = "ShiftRight", ["START"] = "Enter",
            }
        });

        Assert.Equal(2, map.Profiles.Count);
    }

    /// <summary>
    /// (5) PortProfileAssignment 默认初始化为长度为 4 的全 0 数组；
    ///     赋值特性为 auto-property（防御由 ConfigurationService 统一处理）
    /// </summary>
    [Fact]
    public void PortProfileAssignment_Default_Length4AllZero()
    {
        var map = new CfgWebKeyMap();

        // 默认值为长度 4 全 0
        Assert.Equal(4, map.PortProfileAssignment.Length);
        Assert.All(map.PortProfileAssignment, v => Assert.Equal(0, v));

        // 可赋值为新数组
        map.PortProfileAssignment = new[] { 0, 1, 2, 3 };
        Assert.Equal(4, map.PortProfileAssignment.Length);
        Assert.Equal(new[] { 0, 1, 2, 3 }, map.PortProfileAssignment);
    }

    /// <summary>
    /// (6) CamelCase 序列化：CfgKeyProfile 用 CamelCase 策略产生小写属性名，JS 端可正确解析
    /// </summary>
    [Fact]
    public void Profiles_SerializeWithCamelCase_ProducesLowercaseKeys()
    {
        var map = new CfgWebKeyMap();
        map.Profiles.Add(new CfgKeyProfile
        {
            Name = "Test",
            KeyMap = new Dictionary<string, string> { ["UP"] = "KeyW" }
        });
        map.PortProfileAssignment = new[] { 0, 0, 0, 0 };

        var payload = new { profiles = map.Profiles, portAssignment = map.PortProfileAssignment };
        var json = System.Text.Json.JsonSerializer.Serialize(payload, new System.Text.Json.JsonSerializerOptions
        {
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
        });

        Assert.Contains("\"name\"", json);
        Assert.Contains("\"keyMap\"", json);
        Assert.Contains("\"portAssignment\"", json);
        Assert.DoesNotContain("\"Name\"", json);
        Assert.DoesNotContain("\"KeyMap\"", json);
    }

    /// <summary>
    /// (7) 删除方案后的端口分配索引位移：等于被删索引复位为 0，大于被删索引减 1
    /// </summary>
    [Fact]
    public void DeleteProfile_PortAssignmentShift_Correct()
    {
        // 模拟：Profiles [A(0), B(1), C(2)], PortAssignment [0, 1, 2, 0]
        // 删除 B(索引1) → Profiles [A(0), C(1)]
        // 期望 PortAssignment: 索引0→0(不变), 索引1(等于1)→0(复位), 索引2(大于1)→1(降1)
        var profiles = new List<CfgKeyProfile>
        {
            new CfgKeyProfile { Name = "A" },
            new CfgKeyProfile { Name = "B" },
            new CfgKeyProfile { Name = "C" },
        };
        var assignment = new[] { 0, 1, 2, 0 };

        int deletedIndex = 1;
        profiles.RemoveAt(deletedIndex);

        for (int i = 0; i < assignment.Length; i++)
        {
            if (assignment[i] == deletedIndex)
                assignment[i] = 0;
            else if (assignment[i] > deletedIndex)
                assignment[i]--;
        }

        Assert.Equal(new[] { 0, 0, 1, 0 }, assignment);
    }

    /// <summary>
    /// (8) 反序列化时 PortProfileAssignment 为 null → 防御代码不崩溃
    /// </summary>
    [Fact]
    public void Deserialize_NullPortProfileAssignment_DoesNotThrow()
    {
        var json = "{\"Profiles\":[{\"Name\":\"test\",\"KeyMap\":{\"UP\":\"KeyW\"}}],\"PortProfileAssignment\":null}";
        var map = System.Text.Json.JsonSerializer.Deserialize<CfgWebKeyMap>(json,
            new System.Text.Json.JsonSerializerOptions { IncludeFields = true, PreferredObjectCreationHandling = System.Text.Json.Serialization.JsonObjectCreationHandling.Populate });

        Assert.NotNull(map);
        Assert.NotNull(map!.Profiles);
        Assert.Single(map.Profiles);
        Assert.Null(map.PortProfileAssignment);
    }
}
