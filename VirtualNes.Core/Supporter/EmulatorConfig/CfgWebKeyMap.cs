using System.Collections.Generic;

namespace VirtualNes.Core
{
    /// <summary>
    /// Web 运行时键位映射配置。
    /// 支持多命名按键方案和端口自由分配。
    /// 仅用于 Web 前端运行时，不影响 Core 层原生 Win32 键码逻辑。
    /// 使用 auto-property 避免 STJ IncludeFields+Populate 模式下
    /// 字段/属性冲突导致集合元素重复。
    /// </summary>
    public class CfgWebKeyMap
    {
        /// <summary>命名按键方案列表（启动时由 EnsureDefaultWebKeyMap 填充默认值）</summary>
        public List<CfgKeyProfile> Profiles { get; set; } = new List<CfgKeyProfile>();

        /// <summary>端口→方案索引分配，长度固定为 4（端口 0~3）</summary>
        public int[] PortProfileAssignment { get; set; } = new int[] { 0, 0, 0, 0 };
    }
}
