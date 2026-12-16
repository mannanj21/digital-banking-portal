using Serilog.Core;
using Serilog.Events;

namespace Banking.Api.Foundation;

internal sealed class PortalLogFields : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        // ASP.NET Core logging scopes add the raw request path to application events.
        var fields = logEvent.Properties.Keys.ToArray();
        foreach (var field in fields)
        {
            if (field is not ("SourceContext" or "CorrelationId" or "Endpoint" or "StatusCode" or "ElapsedMs" or "ErrorType"))
            {
                logEvent.RemovePropertyIfPresent(field);
            }
        }
    }
}
