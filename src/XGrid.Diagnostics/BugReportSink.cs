using System;
using System.Globalization;
using Serilog.Core;
using Serilog.Events;

namespace XGrid.Diagnostics;

/// <summary>
/// Serilog sink that forwards warning and error events to the centralized
/// bug-report service. The network work happens on a background queue.
/// </summary>
internal sealed class BugReportSink : ILogEventSink, IDisposable
{
    private readonly DiagnosticsOptions _options;
    private readonly BugReportQueue _queue;

    /// <summary>Creates the sink.</summary>
    /// <param name="options">The bug-report endpoint and application identity.</param>
    public BugReportSink(DiagnosticsOptions options)
        : this(options, new BugReportQueue(options))
    {
    }

    /// <summary>Creates the sink with an explicit queue (tests and tools).</summary>
    /// <param name="options">The bug-report endpoint and application identity.</param>
    /// <param name="queue">The queue that receives warning and error reports.</param>
    internal BugReportSink(DiagnosticsOptions options, BugReportQueue queue)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(queue);
        _options = options;
        _queue = queue;
    }

    /// <inheritdoc />
    public void Emit(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        if (logEvent.Level < LogEventLevel.Warning)
        {
            return;
        }

        if (logEvent.Properties.TryGetValue(DiagnosticsOptions.SuppressBugReportProperty, out LogEventPropertyValue? suppress)
            && suppress is ScalarValue { Value: true })
        {
            return;
        }

        string message = logEvent.RenderMessage(CultureInfo.InvariantCulture);
        if (logEvent.Properties.TryGetValue("SourceContext", out LogEventPropertyValue? source)
            && source is ScalarValue { Value: string context }
            && !string.IsNullOrWhiteSpace(context))
        {
            message = context + ": " + message;
        }

        BugReportRequest request = BugReportText.CreateRequest(
            message,
            logEvent.Exception,
            _options,
            nativeSummary: GetString(logEvent, DiagnosticsOptions.NativeSummaryProperty),
            nativeStackTrace: GetString(logEvent, DiagnosticsOptions.NativeStackTraceProperty));
        _queue.Enqueue(request);
    }

    private static string? GetString(LogEvent logEvent, string propertyName)
    {
        return logEvent.Properties.TryGetValue(propertyName, out LogEventPropertyValue? value)
               && value is ScalarValue { Value: string text }
               && !string.IsNullOrWhiteSpace(text)
            ? text
            : null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _queue.Dispose();
    }
}
