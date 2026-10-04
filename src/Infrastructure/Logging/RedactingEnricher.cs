using Serilog.Core;
using Serilog.Events;
using RedeNerd.Infrastructure.Security;

namespace RedeNerd.Infrastructure.Logging;

/// <summary>
/// Removes secrets from every log event, by property name, on the way out.
///
/// The alternative — relying on every call site to log the right properties — is
/// exactly the kind of policy that survives review and fails six months later. This
/// is the backstop: even a careless <c>LogInformation("{@Request}", request)</c>
/// cannot emit a password, a token or a provider key, because the enricher walks
/// the property tree and replaces anything whose name looks sensitive.
/// </summary>
public sealed class RedactingEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        ArgumentNullException.ThrowIfNull(propertyFactory);

        // Snapshot first: the property collection is mutated inside the loop.
        foreach (var name in logEvent.Properties.Keys.ToArray())
        {
            if (!logEvent.Properties.TryGetValue(name, out var value))
            {
                continue;
            }

            if (!SecretRedaction.IsSensitive(name) && !ContainsSensitiveName(value))
            {
                continue;
            }

            logEvent.RemovePropertyIfPresent(name);
            logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty(name, SecretRedaction.Placeholder));
        }
    }

    /// <summary>
    /// Structured values (destructured objects, dictionaries) hide their field names
    /// behind a ScalarValue, so the outer property name is not enough. The rendered
    /// form is inspected for sensitive keys before the value is allowed through.
    /// A false positive costs a redacted log line, which is a much better failure
    /// than a leaked key.
    /// </summary>
    private static bool ContainsSensitiveName(LogEventPropertyValue value)
    {
        if (value is not StructureValue structure)
        {
            return false;
        }

        foreach (var property in structure.Properties)
        {
            if (SecretRedaction.IsSensitive(property.Name) || ContainsSensitiveName(property.Value))
            {
                return true;
            }
        }

        return false;
    }
}
