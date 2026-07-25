using Serilog.Core;
using Serilog.Events;

namespace YXS_NES_Blazor.Server.Logging;

/// <summary>
/// Serilog Enricher：若日志事件未携带 <c>LogCategory</c> 属性，
/// 则默认填充 <c>LogCategory = "System"</c>。
/// <c>InstanceTag</c> 不设默认值——无作用域时保持 null。
/// </summary>
public class NesLogEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory factory)
    {
        if (!logEvent.Properties.ContainsKey("LogCategory"))
        {
            logEvent.AddOrUpdateProperty(
                factory.CreateProperty("LogCategory", "System"));
        }
        // InstanceTag 由 NesLogContext 作用域推入，此处不设默认值。
    }
}
