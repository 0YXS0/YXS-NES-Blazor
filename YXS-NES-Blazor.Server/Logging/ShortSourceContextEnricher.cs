using Serilog.Core;
using Serilog.Events;

namespace YXS_NES_Blazor.Server.Logging;

/// <summary>
/// Serilog Enricher：将 <c>SourceContext</c> 从完整命名空间简化为仅类名。
/// </summary>
public class ShortSourceContextEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory factory)
    {
        if (logEvent.Properties.TryGetValue("SourceContext", out var sc) &&
            sc is ScalarValue sv && sv.Value is string s)
        {
            var shortName = s[(s.LastIndexOf('.') + 1)..];
            logEvent.AddOrUpdateProperty(factory.CreateProperty("SourceContext", shortName));
        }
    }
}
